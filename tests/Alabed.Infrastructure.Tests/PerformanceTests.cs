using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Invoices;
using Alabed.Domain.Entities.Parties;
using Alabed.Domain.Entities.Products;
using Alabed.Domain.Entities.Stock;
using Alabed.Domain.Entities.Units;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>
/// Performance slice: seed a realistic desktop dataset (2,000 products, 5,000 parties,
/// 2,000 posted invoices x 10 lines = 20,000 lines + 20,000 issue movements) into a
/// file-backed SQLite database, then time item search, invoice posting, the two heavy
/// reports and the dashboard. The seed is cached at /tmp/alabed-perf/perf.db so the
/// measure step can be re-run cheaply; bounds are generous desktop ceilings, meant to
/// catch pathological queries, not micro-regressions.
/// </summary>
public class PerformanceTests
{
    private static readonly string Dir = Path.Combine(Path.GetTempPath(), "alabed-perf");
    private static readonly string DbPath = Path.Combine(Dir, "perf.db");
    private static readonly string ResultsPath = Path.Combine(Dir, "results.txt");
    private const int ProductCount = 2000;
    private const int PartyCount = 5000;
    private const int InvoiceCount = 2000;
    private const int LinesPerInvoice = 10;
    private static readonly DateOnly Day0 = new(2026, 9, 1);

    private static AlabedDbContext Open() =>
        new(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite($"Data Source={DbPath}").Options);

    private static async Task<(Guid UnitId, Guid WarehouseId)> EnsureSeededAsync()
    {
        Directory.CreateDirectory(Dir);
        if (File.Exists(DbPath))
        {
            // Non-pooled probe: a pooled handle would keep the deleted inode alive below.
            await using (var probe = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>()
                             .UseSqlite($"Data Source={DbPath};Pooling=False").Options))
            {
                await probe.Database.EnsureCreatedAsync();
                // Model moved since the cache was seeded? Carry it forward instead of failing on missing columns.
                await SchemaUpgrades.UpgradeToCurrentAsync(probe);
                if (await probe.Products.CountAsync() >= ProductCount
                    && await probe.SalesInvoices.CountAsync() >= InvoiceCount)
                {
                    var unitId = await probe.Units.Select(u => u.Id).FirstAsync();
                    var whId = await probe.Warehouses.Select(w => w.Id).FirstAsync();
                    return (unitId, whId);
                }
            }
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.Delete(DbPath);
            foreach (var sidecar in new[] { "-wal", "-shm" })
                if (File.Exists(DbPath + sidecar))
                    File.Delete(DbPath + sidecar);
        }

        await using (var c = Open())
        {
            await c.Database.EnsureCreatedAsync();
            c.ChangeTracker.AutoDetectChangesEnabled = false;
            var uow = new UnitOfWork(c);
            ICatalogRepository cat = new CatalogRepository(c);
            var catalog = new CatalogService(cat, uow);
            var unitId = await catalog.CreateUnitAsync("قطعة");
            var warehouseId = await catalog.CreateWarehouseAsync("المخزن الرئيسي");

            var rng = new Random(42);
            var postedAt = Day0.ToDateTime(new TimeOnly(10, 0), DateTimeKind.Utc);

            // 5,000 parties.
            for (var start = 0; start < PartyCount; start += 1000)
            {
                for (var i = start; i < start + 1000; i++)
                    c.Add(new Party($"C{i:D5}", $"عميل {i}", PartyType.Customer));
                await c.SaveChangesAsync();
            }

            // 2,000 products, each with its base unit row and a large opening movement.
            var products = new List<(Guid ProductId, Guid ProductUnitId)>(ProductCount);
            for (var start = 0; start < ProductCount; start += 500)
            {
                for (var i = start; i < start + 500; i++)
                {
                    var p = new Product($"P{i:D5}", $"منتج {i}", unitId);
                    var pu = p.Units.First(); // ctor adds the base unit at factor 1
                    c.Add(p);
                    c.Add(new StockMovement(
                        p.Id, warehouseId, null, Quantity.FromUnits(100_000), Money.FromPiastres(500),
                        StockMovementType.OpeningBalance, DocumentKind.OpeningBalance, p.Id,
                        postedAt, postedAt));
                    products.Add((p.Id, pu.Id));
                }
                await c.SaveChangesAsync();
            }

            // 2,000 posted invoices x 10 lines, with their 20,000 issue movements.
            var partyIds = await c.Parties.OrderBy(pt => pt.Code).Select(pt => pt.Id).ToListAsync();
            for (var start = 0; start < InvoiceCount; start += 100)
            {
                for (var i = start; i < start + 100; i++)
                {
                    var customerId = partyIds[i % partyIds.Count];
                    var inv = new SalesInvoice(Day0.AddDays(i % 60), customerId, warehouseId: warehouseId,
                        createdAt: postedAt.AddSeconds(i));
                    for (var j = 0; j < LinesPerInvoice; j++)
                    {
                        var (pid, puid) = products[(i * LinesPerInvoice + j) % products.Count];
                        inv.AddLine(pid, puid, $"منتج {(i * LinesPerInvoice + j) % products.Count}",
                            Quantity.FromUnits(1), Quantity.FromUnits(1),
                            Money.FromPiastres(1000 + rng.Next(0, 500)));
                        c.Add(new StockMovement(
                            pid, warehouseId, null, Quantity.FromUnits(1), Money.FromPiastres(500),
                            StockMovementType.SaleIssue, DocumentKind.SalesInvoice, inv.Id,
                            postedAt.AddSeconds(i), postedAt.AddSeconds(i)));
                    }
                    inv.Post($"S{i + 1:D6}", postedAt.AddSeconds(i));
                    c.Add(inv);
                }
                await c.SaveChangesAsync();
            }
        }
        await using (var c2 = Open())
        {
            var unit = await c2.Units.Select(u => u.Id).FirstAsync();
            var wh = await c2.Warehouses.Select(w => w.Id).FirstAsync();
            return (unit, wh);
        }
    }

    [Fact]
    public async Task Seed_dataset()
    {
        var sw = Stopwatch.StartNew();
        await EnsureSeededAsync();
        await using var c = Open();
        (await c.Products.CountAsync()).ShouldBeGreaterThanOrEqualTo(ProductCount);
        (await c.Set<Party>().CountAsync()).ShouldBeGreaterThanOrEqualTo(PartyCount);
        (await c.SalesInvoices.CountAsync()).ShouldBeGreaterThanOrEqualTo(InvoiceCount);
        File.AppendAllLines(ResultsPath, new[] { $"seed: {sw.ElapsedMilliseconds} ms" });
    }

    [Fact]
    public async Task Measure_search_post_reports_dashboard()
    {
        var (unitId, warehouseId) = await EnsureSeededAsync();
        await using var c = Open();
        var clock = new FixedClock(new DateTime(2026, 11, 27, 10, 0, 0, DateTimeKind.Utc));
        ICatalogRepository cat = new CatalogRepository(c);
        ISettingsRepository set = new SettingsRepository(c);
        IUnitOfWork uow = new UnitOfWork(c);
        var seq = new DocumentSequenceRepository(c);
        var sales = new SalesInvoiceRepository(c);
        var pur = new PurchaseInvoiceRepository(c);
        var pays = new PartyPaymentRepository(c);
        var stock = new StockRepository(c);
        var expenses = new ExpenseRepository(c);
        var cheques = new ChequeRepository(c);
        var catalog = new CatalogService(cat, uow);
        var salesSvc = new SalesInvoiceService(sales, pur, cat, stock, seq, pays, set, uow, clock);
        var ledger = new PartyLedgerService(cat, sales, pur, pays);
        var reports = new ReportsService(cat, sales, pur, pays, expenses, cheques, stock, ledger);
        var treasury = new TreasuryJournalService(pays, expenses);
        var dashboard = new DashboardService(cat, sales, pays, cheques, treasury, reports, clock);

        var lines = new List<string>();

        async Task Time(string name, Func<Task> action, long ceilingMs)
        {
            var sw = Stopwatch.StartNew();
            await action();
            sw.Stop();
            lines.Add($"{name}: {sw.ElapsedMilliseconds} ms (ceiling {ceilingMs} ms)");
            sw.ElapsedMilliseconds.ShouldBeLessThan(ceilingMs, $"{name} took {sw.ElapsedMilliseconds} ms");
        }

        // Item search over 2,000 products.
        await Time("search", async () =>
        {
            var hits = await cat.SearchProductsAsync("منتج 1999");
            hits.ShouldNotBeEmpty();
        }, 2_000);

        // Posting a fresh 10-line invoice (validation + sequence + one commit).
        await Time("post-10-line-invoice", async () =>
        {
            var anyProduct = (await cat.SearchProductsAsync("منتج 42"))[0];
            var pu = (await cat.GetProductWithUnitsAsync(anyProduct.Id))!.Units.First().Id;
            var customer = await catalog.CreatePartyAsync($"PERF-{Guid.NewGuid():N}", "عميل قياس", PartyType.Customer);
            var lineInputs = Enumerable.Range(0, 10)
                .Select(_ => new InvoiceLineInput(anyProduct.Id, pu, 1m, 12.50m))
                .ToArray();
            var id = await salesSvc.CreateDraftAsync(new CreateSalesInvoiceInput(
                clock.Today, customer, null, warehouseId, null, null, lineInputs));
            await salesSvc.PostAsync(id, new PostSalesOptions());
        }, 5_000);

        // Heavy reports over the full range.
        await Time("sales-and-profit", async () =>
        {
            var r = await reports.GetSalesAndProfitAsync(Day0, clock.Today);
            r.ShouldNotBeNull();
        }, 20_000);
        await Time("debt-aging", async () =>
        {
            var r = await reports.GetDebtAgingAsync(clock.Today);
            r.ShouldNotBeNull();
        }, 10_000);

        // Dashboard aggregation.
        await Time("dashboard", async () =>
        {
            var d = await dashboard.GetAsync();
            d.ShouldNotBeNull();
        }, 30_000);

        File.AppendAllLines(ResultsPath, lines);
    }
}
