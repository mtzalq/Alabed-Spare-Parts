using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Returns;
using Alabed.Domain.Entities.Stock;
using Alabed.Domain.Services;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>
/// DEF-8 on the sales side. A receipt stamped 10,000.00 for 1,200 units has a unit price of 8.33
/// (833 piastres), so unit x quantity returns 9,996.00: the return loses 4.00 on every full return
/// and a proportional slice of it on every partial. The probes assert the cost the return puts back
/// into stock, to the piastre, on a receipt whose unit price is broken.
/// </summary>
public class SalesReturnSealedCostProbesTests
{
    private sealed record Env(
        AlabedDbContext Ctx, SalesInvoiceService Sales, SalesReturnService Returns,
        Guid Warehouse, Guid Customer, Guid Supplier, Guid Product, Guid ProductUnit, Guid Carton, FixedClock Clock);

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
        var returns = new SalesReturnService(new SalesReturnRepository(c), sales, cat, stock, seq, pays, set, uow, clock);

        var wh = await catalog.CreateWarehouseAsync("الرئيسي");
        var unit = await catalog.CreateUnitAsync("قطعة");
        var customer = await catalog.CreatePartyAsync("C1", "عميل", PartyType.Customer);
        var supplier = await catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        var prod = await catalog.CreateProductAsync("P1", "بلية", unit);
        var pu = (await cat.GetProductWithUnitsAsync(prod))!.Units.First().Id;
        var carton = await catalog.CreateUnitAsync("كرتونة");
        await catalog.AddProductUnitAsync(prod, carton, 12m);
        var cartonPu = (await cat.GetProductWithUnitsAsync(prod))!.Units.Single(u => u.UnitId == carton).Id;

        // DEF-8's receipt: 100 cartons x 12 = 1,200 units for 10,000.00. The unit cost is 8.33
        // (833 piastres), so unit x quantity is 4.00 short of the sealed 10,000.00 on every return.
        var pid = await purSvc.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            new DateOnly(2026, 12, 1), supplier, null, wh, null, null,
            [new InvoiceLineInput(prod, cartonPu, 100m, 100m)]));
        await purSvc.PostAsync(pid);

        return new Env(c, salesSvc, returns, wh, customer, supplier, prod, pu, carton, clock);
    }

    private static async Task<(Guid InvoiceId, Guid LineId)> SellAllAsync(Env e, decimal qty)
    {
        var id = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            new DateOnly(2026, 12, 2), e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, qty, 10m)]));
        await e.Sales.PostAsync(id, new PostSalesOptions());
        var inv = await e.Ctx.SalesInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == id);
        return (id, inv.Lines.Single().Id);
    }

    private static async Task<Guid> ReturnAsync(Env e, Guid invoiceId, Guid lineId, decimal qty)
    {
        var rid = await e.Returns.CreateDraftAsync(new CreateSalesReturnInput(
            new DateOnly(2026, 12, 3), e.Customer, null, invoiceId, null,
            [new SalesReturnLineInput(lineId, e.Product, e.ProductUnit, qty, null)]));
        await e.Returns.PostAsync(rid, new PostReturnOptions(RefundMethod.CreditBalance, "عيب مصنعي"));
        return rid;
    }

    private static async Task<long> ReturnedCostAsync(Env e, Guid returnId)
    {
        var rows = await e.Ctx.StockMovements
            .Where(m => m.SourceDocType == DocumentKind.SalesReturn && m.SourceDocId == returnId)
            .ToListAsync();
        rows.ShouldNotBeEmpty();
        return rows.Sum(r => r.CostAmount!.Value.Piastres);
    }

    [Fact]
    public async Task full_return_puts_back_the_sealed_receipt_value_to_the_piastre()
    {
        var e = await CreateAsync();
        var (invoiceId, lineId) = await SellAllAsync(e, 1200m);

        // The sale left the shelf at the sealed value of the receipt, not at 1,200 x 8.33.
        var issue = await e.Ctx.StockMovements.SingleAsync(m =>
            m.SourceDocType == DocumentKind.SalesInvoice && m.SourceDocId == invoiceId);
        issue.CostAmount!.Value.Piastres.ShouldBe(-1000000);
        issue.UnitCost!.Value.Piastres.ShouldBe(833);

        var retId = await ReturnAsync(e, invoiceId, lineId, 1200m);

        // Old behaviour: 1,200 x 8.33 = 9,996.00, i.e. 4.00 of cost lost on one return.
        (await ReturnedCostAsync(e, retId)).ShouldBe(1000000);
    }

    [Fact]
    public async Task partial_return_takes_its_proportional_share_and_two_partials_never_exceed_the_sealed_total()
    {
        var e = await CreateAsync();
        var (invoiceId, lineId) = await SellAllAsync(e, 1200m);

        var first = await ReturnAsync(e, invoiceId, lineId, 400m);
        (await ReturnedCostAsync(e, first)).ShouldBe(333333); // 10,000.00 x 400/1,200

        var second = await ReturnAsync(e, invoiceId, lineId, 800m);
        (await ReturnedCostAsync(e, second)).ShouldBe(666667); // the remainder, exact

        ((await ReturnedCostAsync(e, first)) + (await ReturnedCostAsync(e, second))).ShouldBe(1000000);
    }

    [Fact]
    public async Task legacy_issue_without_a_source_line_key_also_takes_the_sealed_share()
    {
        var e = await CreateAsync();
        var (invoiceId, lineId) = await SellAllAsync(e, 1200m);

        // The schema-14 shape: the issue row carries no source-line key, so the allocation path
        // cannot be used and the return falls back to the proven one-to-one match.
        await e.Ctx.Database.ExecuteSqlRawAsync(
            "UPDATE StockMovements SET SourceLineId = NULL WHERE SourceDocId = {0} AND SourceLineId IS NOT NULL",
            invoiceId);

        var partial = await ReturnAsync(e, invoiceId, lineId, 400m);
        (await ReturnedCostAsync(e, partial)).ShouldBe(333333);
    }
}
