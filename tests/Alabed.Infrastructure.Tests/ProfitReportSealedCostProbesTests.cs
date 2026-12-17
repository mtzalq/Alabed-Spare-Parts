using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Products;
using Alabed.Domain.Services;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>
/// The profit report must read the cost the ledger stamped, not re-produce it as unit x quantity.
/// On old-shape rows (an issue movement with no source-line key) it used to fall back to the rounded
/// unit price: a 10,000.00 receipt of 1,200 units reports 9,996.00 of cost, so the report and the
/// ledger disagree by 4.00 and the shopkeeper has to choose which of his own numbers to believe.
/// </summary>
public class ProfitReportSealedCostProbesTests
{
    private sealed record Env(
        AlabedDbContext Ctx, SalesInvoiceService Sales, ReportsService Reports,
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
        var reports = new ReportsService(cat, sales, pur, pays,
            new ExpenseRepository(c), new ChequeRepository(c), stock,
            new PartyLedgerService(cat, sales, pur, pays));

        var wh = await catalog.CreateWarehouseAsync("الرئيسي");
        var unit = await catalog.CreateUnitAsync("قطعة");
        var customer = await catalog.CreatePartyAsync("C1", "عميل", PartyType.Customer);
        var supplier = await catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        var prod = await catalog.CreateProductAsync("P1", "بلية", unit);
        var pu = (await cat.GetProductWithUnitsAsync(prod))!.Units.First().Id;
        var carton = await catalog.CreateUnitAsync("كرتونة");
        await catalog.AddProductUnitAsync(prod, carton, 12m);
        var cartonPu = (await cat.GetProductWithUnitsAsync(prod))!.Units.Single(u => u.UnitId == carton).Id;

        // DEF-8's receipt again: 100 cartons x 12 = 1,200 units for 10,000.00, unit cost 8.33.
        var pid = await purSvc.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            new DateOnly(2026, 12, 1), supplier, null, wh, null, null,
            [new InvoiceLineInput(prod, cartonPu, 100m, 100m)]));
        await purSvc.PostAsync(pid);

        var sid = await salesSvc.CreateDraftAsync(new CreateSalesInvoiceInput(
            new DateOnly(2026, 12, 2), customer, null, wh, null, null,
            [new InvoiceLineInput(prod, pu, 1200m, 10m)]));
        await salesSvc.PostAsync(sid, new PostSalesOptions());

        // The old shape: the issue movement carries no source-line key, so the report cannot attribute it
        // to a line and has to fall back.
        await c.Database.ExecuteSqlRawAsync(
            "UPDATE StockMovements SET SourceLineId = NULL WHERE SourceDocId = {0} AND SourceLineId IS NOT NULL", sid);

        return new Env(c, salesSvc, reports, wh, customer, supplier, prod, pu);
    }

    [Fact]
    public async Task profit_report_reads_the_sealed_cost_on_old_shape_rows()
    {
        var e = await CreateAsync();
        var day = new DateOnly(2026, 12, 2);

        var rep = await e.Reports.GetSalesAndProfitAsync(day, day);

        rep.TotalRevenue.Piastres.ShouldBe(1200000);   // 1,200 x 10.00
        // Old behaviour: 1,200 x 8.33 = 9,996.00, so the report disagreed with the ledger by 4.00.
        rep.TotalCost.Piastres.ShouldBe(1000000);      // the sealed receipt value, 10,000.00
        rep.GrossProfit.Piastres.ShouldBe(200000);     // 2,000.00
    }
}
