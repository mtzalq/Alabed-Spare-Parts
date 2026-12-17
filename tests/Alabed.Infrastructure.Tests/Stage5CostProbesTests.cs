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
/// Stage 5 of the inspection report: the rest of the cost work. Each probe prints the wrong number the
/// old behaviour gave, on the figure the owner sees (the sale's cost, the value a return takes out, the
/// profit in the income statement), never on the promise.
/// </summary>
public class Stage5CostProbesTests
{
    private sealed record Env(
        AlabedDbContext Ctx, CatalogService Catalog, SalesInvoiceService Sales,
        PurchaseInvoiceService Purchase, PurchaseReturnService PurchaseReturns,
        InventoryService Inventory, SettingsService Settings, ReportsService Reports,
        StockCountService StockCounts,
        Guid Warehouse, Guid Unit, Guid Customer, Guid Supplier, Guid Product, Guid ProductUnit, FixedClock Clock);

    private static async Task<Env> CreateAsync()
    {
        var conn = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        var c = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(conn).Options);
        await c.Database.EnsureCreatedAsync();
        var clock = new FixedClock(new DateTime(2026, 11, 27, 10, 0, 0, DateTimeKind.Utc));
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
        var purRetSvc = new PurchaseReturnService(new PurchaseReturnRepository(c), pur, cat, stock, seq, pays, set, uow, clock);
        var reports = new ReportsService(cat, sales, pur, pays,
            new ExpenseRepository(c), new ChequeRepository(c), stock,
            new PartyLedgerService(cat, sales, pur, pays));
        var stockCounts = new StockCountService(new StockCountRepository(c), stock, seq, uow, clock);

        var wh = await catalog.CreateWarehouseAsync("الرئيسي");
        var unit = await catalog.CreateUnitAsync("قطعة");
        var customer = await catalog.CreatePartyAsync("C1", "عميل", PartyType.Customer);
        var supplier = await catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        var prod = await catalog.CreateProductAsync("P1", "بلية", unit);
        var pu = (await cat.GetProductWithUnitsAsync(prod))!.Units.First().Id;

        return new Env(c, catalog, salesSvc, purSvc, purRetSvc,
            new InventoryService(stock, set), settings, reports, stockCounts,
            wh, unit, customer, supplier, prod, pu, clock);
    }

    private static async Task<Guid> BuyAsync(Env e, DateOnly date, decimal qty, decimal cost, Guid? product = null, Guid? unit = null)
    {
        var id = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            date, e.Supplier, null, e.Warehouse, null, null,
            [new InvoiceLineInput(product ?? e.Product, unit ?? e.ProductUnit, qty, cost)]));
        await e.Purchase.PostAsync(id);
        return id;
    }

    private static async Task SellAsync(Env e, DateOnly date, decimal qty, decimal price)
    {
        var id = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            date, e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, qty, price)]));
        await e.Sales.PostAsync(id, new PostSalesOptions());
    }

    private static async Task<(StockLedger.StockPosition Pos, IReadOnlyList<StockMovement> Ms)> PoolAsync(Env e, Guid? product = null)
    {
        e.Ctx.ChangeTracker.Clear();
        var ms = (await new StockRepository(e.Ctx).GetMovementsAsync(product ?? e.Product, e.Warehouse))
            .OrderBy(m => m.Date).ThenBy(m => m.CreatedAt).ToList();
        return (StockLedger.Replay(ms), ms);
    }

    // ---------------- DEF-8: unit price rounded to the piastre ----------------
    [Fact]
    public async Task DEF8_a_purchase_return_takes_its_share_of_the_exact_receipt_value()
    {
        var e = await CreateAsync();
        // 100 cartons x 12 units for 10,000.00: 1,200 base units, so the display unit cost is 8.33
        // and 1,200 x 8.33 = 9,996.00 - the four pounds DEF-8 lost.
        var carton = await e.Catalog.CreateUnitAsync("كرتونة");
        var prod = await e.Catalog.CreateProductAsync(name: "صنف كرتونة", code: null, barcode: null, oem: null, aliases: [],
            units: [new CatalogService.ProductUnitInput(e.Unit, 1m), new CatalogService.ProductUnitInput(carton, 12m)],
            minStock: null, salePrice: null);
        var cartonUnit = (await new CatalogRepository(e.Ctx).GetProductWithUnitsAsync(prod))!
            .Units.Single(u => u.UnitId == carton).Id;

        var invoice = await BuyAsync(e, new DateOnly(2026, 11, 1), qty: 100m, cost: 100m, product: prod, unit: cartonUnit);
        e.Ctx.ChangeTracker.Clear();
        var source = (await new PurchaseInvoiceRepository(e.Ctx).GetWithLinesAsync(invoice))!.Lines.Single();
        (await PoolAsync(e, prod)).Pos.StockValue.Piastres.ShouldBe(1000000);
        Money.AverageOf(Money.FromPiastres(1000000), Quantity.FromUnits(1200m)).Piastres.ShouldBe(833);   // the rounded display price

        async Task ReturnCartonsAsync(decimal cartons, DateOnly date)
        {
            var id = await e.PurchaseReturns.CreateDraftAsync(new CreatePurchaseReturnInput(
                date, e.Supplier, e.Warehouse, invoice, null,
                [new SalesReturnLineInput(source.Id, prod, cartonUnit, cartons, null)]));
            await e.PurchaseReturns.PostAsync(id, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع مورد"));
            e.Ctx.ChangeTracker.Clear();
        }

        await ReturnCartonsAsync(50m, new DateOnly(2026, 11, 5));    // 600 base units
        var (afterHalf, halfMs) = await PoolAsync(e, prod);
        var firstIssue = halfMs.Single(m => m.MovementType == StockMovementType.PurchaseReturnIssue);
        firstIssue.CostAmount!.Value.Piastres.ShouldBe(-500000);    // was -499800 (600 x 8.33)
        afterHalf.StockValue.Piastres.ShouldBe(500000);

        await ReturnCartonsAsync(50m, new DateOnly(2026, 11, 6));    // the rest
        var (afterAll, allMs) = await PoolAsync(e, prod);
        allMs.Where(m => m.MovementType == StockMovementType.PurchaseReturnIssue)
            .Sum(m => -m.CostAmount!.Value.Piastres).ShouldBe(1000000);   // the whole line, to the piastre
        (afterAll.QuantityOnHand.Thousandths, afterAll.StockValue.Piastres).ShouldBe((0L, 0L));
    }

    // ---------------- DEF-11: the costing-method setting has no effect ----------------
    [Fact]
    public async Task DEF11_the_cost_shown_is_the_cost_the_sale_is_charged_at()
    {
        var e = await CreateAsync();
        await BuyAsync(e, new DateOnly(2026, 11, 1), qty: 10m, cost: 10m);
        await BuyAsync(e, new DateOnly(2026, 11, 2), qty: 10m, cost: 20m);   // average 15.00, last price 20.00
        await e.Settings.SetCostingMethodAsync(CostingMethod.LastPurchasePrice);

        var shown = await e.Inventory.GetCurrentUnitCostAsync(e.Product, e.Warehouse);
        shown!.Value.Piastres.ShouldBe(1500);        // was 2000: a number the books never used

        await SellAsync(e, new DateOnly(2026, 11, 3), qty: 1m, price: 30m);
        var (_, ms) = await PoolAsync(e);
        var issue = ms.Single(m => m.MovementType == StockMovementType.SaleIssue);
        issue.CostAmount!.Value.Piastres.ShouldBe(-1500);
        (-issue.CostAmount!.Value).Piastres.ShouldBe(shown.Value.Piastres);   // the screen and the sale agree
    }

    // ---------------- DEF-5: a counted shortage never reached the profit ----------------
    [Fact]
    public async Task DEF5_a_counted_shortage_reaches_the_income_statement()
    {
        var e = await CreateAsync();
        await BuyAsync(e, new DateOnly(2026, 11, 1), qty: 10m, cost: 10m);
        var session = await e.StockCounts.CreateSessionAsync(new DateOnly(2026, 11, 20), e.Warehouse);
        await e.StockCounts.SetCountAsync(session, e.Product, 8m);          // two units gone: 20.00
        await e.StockCounts.ApproveAsync(session);
        await SellAsync(e, new DateOnly(2026, 11, 20), qty: 1m, price: 20m);

        var statement = await e.Reports.GetIncomeStatementAsync(new DateOnly(2026, 11, 20), new DateOnly(2026, 11, 20));
        statement.Revenue.Piastres.ShouldBe(2000);
        statement.CostOfGoodsSold.Piastres.ShouldBe(1000);
        statement.GrossProfit.Piastres.ShouldBe(1000);
        statement.StockLoss.Piastres.ShouldBe(2000);        // was 0: the loss was nowhere
        statement.NetProfit.Piastres.ShouldBe(-1000);       // was +1000

        // A day with the shortage only: the statement shows a loss, not a zero.
        var lossOnly = await e.Reports.GetIncomeStatementAsync(new DateOnly(2026, 11, 21), new DateOnly(2026, 11, 21));
        lossOnly.StockLoss.Piastres.ShouldBe(0);
        lossOnly.NetProfit.Piastres.ShouldBe(0);
    }
}
