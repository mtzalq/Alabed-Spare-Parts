using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Documents;
using Alabed.Domain.Services;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>
/// 12.2: increasing a line on a POSTED sale used to stamp the added issue at the rounded pool unit price times
/// the quantity. The pool knows the exact value of what it gives out, so the increase must take that share.
/// The probe uses a receipt whose unit cost is not a whole piastre (100 cartons x 12 = 1,200 units for 10,000.00,
/// unit 8.33) and asserts the added movement to the piastre.
/// </summary>
public class SalesEditIncreaseSealedCostProbesTests
{
    private sealed record Env(
        AlabedDbContext Ctx, SalesInvoiceService Sales, SalesInvoiceEditService Edits,
        Guid Warehouse, Guid Customer, Guid Supplier, Guid Product, Guid ProductUnit);

    private static async Task<Env> CreateAsync()
    {
        var conn = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        var c = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(conn).Options);
        await c.Database.EnsureCreatedAsync();
        var clock = new FixedClock(new DateTime(2026, 12, 10, 10, 0, 0, DateTimeKind.Utc));
        ICatalogRepository cat = new CatalogRepository(c);
        ISettingsRepository set = new SettingsRepository(c);
        IUnitOfWork uow = new UnitOfWork(c);
        var seq = new DocumentSequenceRepository(c);
        var sales = new SalesInvoiceRepository(c);
        var pur = new PurchaseInvoiceRepository(c);
        var pays = new PartyPaymentRepository(c);
        var stock = new StockRepository(c);
        var catalog = new CatalogService(cat, uow);
        var settings = new SettingsService(set, uow);
        await settings.SetTrackInventoryAsync(true);
        var salesSvc = new SalesInvoiceService(sales, pur, cat, stock, seq, pays, set, uow, clock);
        var purSvc = new PurchaseInvoiceService(pur, cat, stock, seq, set, uow, clock);
        var edits = new SalesInvoiceEditService(sales, pur, cat, stock, pays, set, uow, clock, new AllowAllGate(),
            new AuditLogRepository(c), new SalesReturnRepository(c), new InstallmentRepository(c), new InvoiceRevisionRepository(c));

        var wh = await catalog.CreateWarehouseAsync("الرئيسي");
        var unit = await catalog.CreateUnitAsync("قطعة");
        var customer = await catalog.CreatePartyAsync("C1", "عميل", PartyType.Customer);
        var supplier = await catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        var prod = await catalog.CreateProductAsync("P1", "بلية", unit);
        var pu = (await cat.GetProductWithUnitsAsync(prod))!.Units.First().Id;
        var carton = await catalog.CreateUnitAsync("كرتونة");
        await catalog.AddProductUnitAsync(prod, carton, 12m);
        var cartonPu = (await cat.GetProductWithUnitsAsync(prod))!.Units.Single(u => u.UnitId == carton).Id;

        // 100 cartons x 12 = 1,200 units for 10,000.00: the base unit cost is 8.33, not a whole piastre.
        var pid = await purSvc.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            new DateOnly(2026, 12, 1), supplier, null, wh, null, null,
            [new InvoiceLineInput(prod, cartonPu, 100m, 100m)]));
        await purSvc.PostAsync(pid);

        return new Env(c, salesSvc, edits, wh, customer, supplier, prod, pu);
    }

    private sealed class AllowAllGate : IPostedEditGate
    {
        public Task RunAsync(Func<Task> work, CancellationToken ct = default) => work();
    }

    [Fact]
    public async Task increasing_a_posted_sale_takes_the_pools_exact_value_not_unit_times_quantity()
    {
        var e = await CreateAsync();
        var day = new DateOnly(2026, 12, 2);

        var sid = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            day, e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 100m, 10m)]));
        await e.Sales.PostAsync(sid, new PostSalesOptions());
        var lineId = (await e.Ctx.SalesInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == sid)).Lines.Single().Id;

        var firstIssue = await e.Ctx.StockMovements.AsNoTracking().SingleAsync(m =>
            m.SourceDocType == DocumentKind.SalesInvoice && m.SourceDocId == sid);
        firstIssue.UnitCost!.Value.Piastres.ShouldBe(833);
        firstIssue.CostAmount!.Value.Piastres.ShouldBe(-83333);   // 10,000.00 x 100/1,200, the exact share

        // Increase the line from 100 to 200 units.
        await e.Edits.EditPostedSalesInvoiceAsync(sid, new EditPostedSalesInput(
            day, null, e.Customer, null, null, null,
            [new EditPostedLineInput(lineId, e.Product, e.ProductUnit, 200m, 10m)]),
            "زيادة الكمية بعد ما العميل طلب", 0);

        var issues = await e.Ctx.StockMovements.AsNoTracking()
            .Where(m => m.SourceDocType == DocumentKind.SalesInvoice && m.SourceDocId == sid)
            .ToListAsync();
        issues.Count.ShouldBe(2);
        var added = issues.OrderBy(m => m.CreatedAt).ThenBy(m => m.Id).Last();

        // Old behaviour: 100 x 8.33 = 83,300. The pool's exact share is 83,333.
        added.CostAmount!.Value.Piastres.ShouldBe(-83333);
        // And the two together are the exact share of 200 of 1,200 units, never over the sealed 1,000,000.
        issues.Sum(m => m.CostAmount!.Value.Piastres).ShouldBe(-166666);
        Math.Abs(issues.Sum(m => m.CostAmount!.Value.Piastres)).ShouldBeLessThanOrEqualTo(1000000);
    }
}
