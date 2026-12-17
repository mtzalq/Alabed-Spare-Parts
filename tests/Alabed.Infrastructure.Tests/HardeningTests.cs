using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Returns;
using Alabed.Domain.Services;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>Hardening: return mirroring with discounts, concurrent posts, restore-then-continue.</summary>
public class HardeningTests
{
    // ---------- returns mirror the original line pricing (rounding drift, reviewer #5) ----------

    [Fact]
    public async Task Linked_full_return_mirrors_line_prices_and_discounts_exactly()
    {
        var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        var c = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(conn).Options);
        await c.Database.EnsureCreatedAsync();
        var clock = new FixedClock(new DateTime(2026, 11, 27, 10, 0, 0, DateTimeKind.Utc));
        ICatalogRepository cat = new CatalogRepository(c); ISettingsRepository set = new SettingsRepository(c);
        IUnitOfWork uow = new UnitOfWork(c); var seq = new DocumentSequenceRepository(c);
        var sales = new SalesInvoiceRepository(c); var pur = new PurchaseInvoiceRepository(c);
        var pays = new PartyPaymentRepository(c); var stock = new StockRepository(c);
        var rets = new SalesReturnRepository(c);
        var catalog = new CatalogService(cat, uow);
        var salesSvc = new SalesInvoiceService(sales, pur, cat, stock, seq, pays, set, uow, clock);
        var retSvc = new SalesReturnService(rets, sales, cat, stock, seq, pays, set, uow, clock);
        var ledger = new PartyLedgerService(cat, sales, pur, pays, salesReturns: rets);

        var unit = await catalog.CreateUnitAsync("قطعة");
        var customer = await catalog.CreatePartyAsync("C1", "عميل", PartyType.Customer);
        var prod = await catalog.CreateProductAsync("P1", "بلية", unit);
        var wh = await TestStock.SeedAsync(c, prod);
        var pu = (await cat.GetProductWithUnitsAsync(prod))!.Units.First().Id;

        // Two lines with awkward percentages (3 x 3.33 @ 33%, 1 x 0.01) + 10% invoice discount.
        var invoiceId = await salesSvc.CreateDraftAsync(new CreateSalesInvoiceInput(
            clock.Today, customer, null, wh, null, null,
            [
                new InvoiceLineInput(prod, pu, 3m, 3.33m, DiscountKind.Percentage, 33m),
                new InvoiceLineInput(prod, pu, 1m, 0.01m),
            ],
            InvoiceDiscountKind: DiscountKind.Percentage, InvoiceDiscountValue: 10m));
        await salesSvc.PostAsync(invoiceId, new PostSalesOptions());
        var invoice = (await sales.GetWithLinesAsync(invoiceId))!;

        // Sanity on the original math: Subtotal = sum of rounded lines, Total = Subtotal - header discount.
        invoice.Subtotal.Piastres.ShouldBe(670); // 669 + 1
        invoice.Total.Piastres.ShouldBe(603);    // 670 - 67 (10% of 670 = 67.0)
        invoice.Subtotal.ShouldBe(invoice.Lines.Aggregate(Money.Zero, (s, l) => s + l.LineTotal));

        // Full linked return: every source line, full quantity.
        var returnId = await retSvc.CreateDraftAsync(new CreateSalesReturnInput(
            clock.Today, customer, null, invoiceId, null,
            invoice.Lines.Select(l => new SalesReturnLineInput(l.Id, l.ProductId, l.ProductUnitId, l.Quantity.ToUnits(), null)).ToList()));
        await retSvc.PostAsync(returnId, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع كامل"));

        var ret = (await rets.GetWithLinesAsync(returnId))!;
        // T-RET-02b: return lines mirror the original price and line discount exactly.
        foreach (var line in ret.Lines)
        {
            var source = invoice.Lines.Single(l => l.Id == line.SourceInvoiceLineId);
            line.UnitPrice.ShouldBe(source.UnitPrice);
            line.LineTotal.ShouldBe(source.LineTotal);
        }
        // v24 PO decision: the header discount IS apportioned into linked returns, so a full
        // return credits the invoice net exactly - the customer is never credited more than paid.
        ret.Subtotal.ShouldBe(invoice.Subtotal);              // 670 mirrored
        ret.Total.ShouldBe(invoice.Total);                    // 603 = 670 - 67
        ret.Lines.Sum(l => l.InvoiceDiscountShare.Piastres).ShouldBe(67);
        ret.Lines.Single(l => l.ProductName == invoice.Lines.First().ProductName && l.Quantity.ToUnits() == 3m)
            .InvoiceDiscountShare.Piastres.ShouldBe(67);      // line 1 carries the whole share (66.9 -> largest remainder)

        var balance = await ledger.GetBalanceAsync(customer);
        balance.Piastres.ShouldBe(0);                         // invoice 603 - return 603
    }

    // ---------- concurrency: two posts racing on the same document sequence and stock ----------

    [Fact]
    public async Task Two_concurrent_posts_never_share_a_number_and_stock_stays_consistent()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"alabed-race-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "alabed.db");

        // Shared setup on one context.
        Guid productId, productUnitId, warehouseId, customerId;
        await using (var setup = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>()
            .UseSqlite($"Data Source={file}").Options))
        {
            await setup.Database.EnsureCreatedAsync();
            var clock = new FixedClock(new DateTime(2026, 11, 27, 10, 0, 0, DateTimeKind.Utc));
            ICatalogRepository cat = new CatalogRepository(setup);
            IUnitOfWork uow = new UnitOfWork(setup);
            var catalog = new CatalogService(cat, uow);
            await new SettingsService(new SettingsRepository(setup), uow).SetTrackInventoryAsync(true);
            var unit = await catalog.CreateUnitAsync("قطعة");
            warehouseId = await catalog.CreateWarehouseAsync("الرئيسي");
            customerId = await catalog.CreatePartyAsync("C1", "عميل", PartyType.Customer);
            productId = await catalog.CreateProductAsync("P1", "بلية", unit);
            productUnitId = (await cat.GetProductWithUnitsAsync(productId))!.Units.First().Id;
            await new StockRepository(setup).AddMovementAsync(new Alabed.Domain.Entities.Stock.StockMovement(
                productId, warehouseId, null, Domain.Common.Quantity.FromUnits(10m), Money.FromPounds(5m),
                StockMovementType.OpeningBalance, DocumentKind.OpeningBalance, productId,
                clock.UtcNow, clock.UtcNow));
            await uow.SaveChangesAsync();
        }

        async Task<string> PostOneAsync()
        {
            await using var ctx = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>()
                .UseSqlite($"Data Source={file}").Options);
            var clock = new FixedClock(new DateTime(2026, 11, 27, 10, 0, 0, DateTimeKind.Utc));
            var svc = new SalesInvoiceService(
                new SalesInvoiceRepository(ctx), new PurchaseInvoiceRepository(ctx),
                new CatalogRepository(ctx), new StockRepository(ctx),
                new DocumentSequenceRepository(ctx), new PartyPaymentRepository(ctx),
                new SettingsRepository(ctx), new UnitOfWork(ctx), clock);
            var id = await svc.CreateDraftAsync(new CreateSalesInvoiceInput(
                clock.Today, customerId, null, warehouseId, null, null,
                [new InvoiceLineInput(productId, productUnitId, 8m, 10m)]));
            var result = await svc.PostAsync(id, new PostSalesOptions());
            return result.Number;
        }

        // Both drafts first, then both posts race on the sequence row and the stock check.
        var results = await Task.WhenAll(
            PostOneAsync().ContinueWith(t => t.IsFaulted ? null : t.Result),
            PostOneAsync().ContinueWith(t => t.IsFaulted ? null : t.Result));

        var succeeded = results.Where(r => r is not null).ToList();
        succeeded.Count.ShouldBe(1); // single-writer SQLite serializes; the loser fails cleanly

        await using var verify = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>()
            .UseSqlite($"Data Source={file}").Options);
        var posted = await verify.SalesInvoices.Where(i => i.Status == DocumentStatus.Posted).ToListAsync();
        posted.Select(i => i.Number).Distinct().Count().ShouldBe(posted.Count); // never a duplicate number
        var movements = await verify.StockMovements.Where(m => m.MovementType == StockMovementType.SaleIssue).ToListAsync();
        movements.Sum(m => m.BaseQuantity.Thousandths).ShouldBe(-8000); // 8 out, not 16: no oversell
    }

    // ---------- restore-then-continue ----------

    [Fact]
    public async Task Numbering_continues_after_restore_without_duplicates()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"alabed-restore-cont-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "alabed.db");

        async Task<string> PostInvoiceAsync()
        {
            using var host = AppHost.Build(file);
            await AppHost.InitializeDatabaseAsync(host.Services, trialItemNamesFile: Path.Combine(dir, "no-items.txt"));
            using var scope = host.Services.CreateScope();
            var catalog = scope.ServiceProvider.GetRequiredService<CatalogService>();
            var sales = scope.ServiceProvider.GetRequiredService<SalesInvoiceService>();
            var unitId = await catalog.CreateUnitAsync($"وحدة-{Guid.NewGuid():N}".Substring(0, 12));
            var customerId = await catalog.CreatePartyAsync($"C-{Guid.NewGuid():N}".Substring(0, 10), "عميل", PartyType.Customer);
            var productId = await catalog.CreateProductAsync($"P-{Guid.NewGuid():N}".Substring(0, 10), "صنف", unitId);
            var warehouseId = await TestStock.SeedAsync(scope.ServiceProvider.GetRequiredService<AlabedDbContext>(), productId);
            var productUnitId = (await scope.ServiceProvider.GetRequiredService<ICatalogRepository>()
                .GetProductWithUnitsAsync(productId))!.Units.First().Id;
            var id = await sales.CreateDraftAsync(new CreateSalesInvoiceInput(
                new DateOnly(2026, 11, 27), customerId, null, warehouseId, null, null,
                [new InvoiceLineInput(productId, productUnitId, 1m, 10m)]));
            return (await sales.PostAsync(id, new PostSalesOptions())).Number;
        }

        var first = await PostInvoiceAsync();
        var backup = await BackupService.BackupAsync(file, Path.Combine(dir, "Backups"));
        var second = await PostInvoiceAsync();
        first.ShouldBe("1");
        second.ShouldBe("2");

        await BackupService.RestoreAsync(file, backup); // rolls back to just after invoice 1

        var third = await PostInvoiceAsync();
        third.ShouldBe("2"); // the sequence row was restored: next number is 2 again, no duplicate

        using var finalHost = AppHost.Build(file);
        await AppHost.InitializeDatabaseAsync(finalHost.Services, trialItemNamesFile: Path.Combine(dir, "no-items.txt"));
        using var finalScope = finalHost.Services.CreateScope();
        var repo = finalScope.ServiceProvider.GetRequiredService<ISalesInvoiceRepository>();
        var posted = await repo.ListPostedAsync();
        posted.Count.ShouldBe(2);
        posted.Select(i => i.Number).Distinct().Count().ShouldBe(2);
    }
}
