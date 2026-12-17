using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Payments;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>RPT backend: statement + pending cheques, daily treasury, sales/profit, valuation, low stock, top items.</summary>
public class ReportTests
{
    public sealed class Env : IAsyncDisposable
    {
        public required AlabedDbContext Ctx;
        public required ReportsService Reports = null!;
        public required ChequeService Cheques = null!;
        public required ExpenseService Expenses = null!;
        public required PaymentService Payments = null!;
        public required CatalogService Catalog = null!;
        public required SalesInvoiceService Sales = null!;
        public required PurchaseInvoiceService Purchase = null!;
        public required Guid Warehouse;
        public required Guid Cash;
        public required Guid Customer;
        public required Guid Supplier;
        public required Guid Product;
        public required Guid ProductUnit;

        public static async Task<Env> CreateAsync()
        {
            var conn = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
            await conn.OpenAsync();
            var c = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(conn).Options);
            await c.Database.EnsureCreatedAsync();
            var clock = new FixedClock(new DateTime(2026, 11, 27, 10, 0, 0, DateTimeKind.Utc));
            ICatalogRepository cat = new CatalogRepository(c); ISettingsRepository set = new SettingsRepository(c);
            IUnitOfWork uow = new UnitOfWork(c); var seq = new DocumentSequenceRepository(c);
            var sales = new SalesInvoiceRepository(c); var pur = new PurchaseInvoiceRepository(c);
            var pays = new PartyPaymentRepository(c); var stock = new StockRepository(c);
            var cheques = new ChequeRepository(c); var exps = new ExpenseRepository(c);
            IAuditLogRepository audit = new AuditLogRepository(c);
            var catalog = new CatalogService(cat, uow);
            var settings = new SettingsService(set, uow);
            await settings.SetTrackInventoryAsync(true);
            var salesSvc = new SalesInvoiceService(sales, pur, cat, stock, seq, pays, set, uow, clock, audit);
            var purSvc = new PurchaseInvoiceService(pur, cat, stock, seq, set, uow, clock);
            var paySvc = new PaymentService(pays, sales, pur, seq, uow, clock, audit);
            var chequeSvc = new ChequeService(cheques, cat, paySvc, uow, clock, audit);
            var expSvc = new ExpenseService(exps, new ExpenseCategoryRepository(c), cat, seq, uow, clock, audit);
            var ledger = new PartyLedgerService(cat, sales, pur, pays);
            var reports = new ReportsService(cat, sales, pur, pays, exps, cheques, stock, ledger);

            var wh = await catalog.CreateWarehouseAsync("الرئيسي");
            var cash = await catalog.CreatePaymentMethodAsync("نقدي");
            var unit = await catalog.CreateUnitAsync("قطعة");
            var customer = await catalog.CreatePartyAsync("C1", "عميل", PartyType.Customer);
            var supplier = await catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
            var prod = await catalog.CreateProductAsync("P1", "بلية", unit);
            var pu = (await cat.GetProductWithUnitsAsync(prod))!.Units.First().Id;

            return new Env
            {
                Ctx = c, Reports = reports, Cheques = chequeSvc, Expenses = expSvc, Payments = paySvc,
                Catalog = catalog, Sales = salesSvc, Purchase = purSvc,
                Warehouse = wh, Cash = cash, Customer = customer, Supplier = supplier,
                Product = prod, ProductUnit = pu,
            };
        }

        public async Task BuyAndSellAsync(decimal buyQty, decimal buyCost, decimal sellQty, decimal sellPrice)
        {
            var p = await Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
                new DateOnly(2026, 11, 27), Supplier, null, Warehouse, null, null,
                [new InvoiceLineInput(Product, ProductUnit, buyQty, buyCost)]));
            await Purchase.PostAsync(p);
            var s = await Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
                new DateOnly(2026, 11, 27), Customer, null, Warehouse, null, null,
                [new InvoiceLineInput(Product, ProductUnit, sellQty, sellPrice)]));
            await Sales.PostAsync(s, new PostSalesOptions());
        }

        public async ValueTask DisposeAsync() => await Ctx.DisposeAsync();
    }

    [Fact]
    public async Task Statement_carries_the_pending_cheques_line()
    {
        await using var e = await Env.CreateAsync();
        await e.BuyAndSellAsync(10m, 6m, 3m, 10m); // customer owes 30
        await e.Cheques.RecordAsync(ChequeDirection.Incoming, e.Customer, "123", "بنك مصر",
            new DateOnly(2026, 12, 1), 1000m);

        var report = await e.Reports.GetPartyStatementAsync(e.Customer);

        report.Statement.FinalBalance.Piastres.ShouldBe(3000);
        report.PendingIncomingCheques.Piastres.ShouldBe(100000);
        report.Statement.Entries.ShouldContain(x => x.Description == "فاتورة بيع");
    }

    [Fact]
    public async Task Daily_treasury_summary_splits_in_out_per_method()
    {
        await using var e = await Env.CreateAsync();
        var day = new DateOnly(2026, 11, 27);
        await e.Payments.CreateAsync(day, e.Customer, PaymentDirection.Receipt, 500m, e.Cash, []);
        var cat = await e.Expenses.AddCategoryAsync("كهرباء");
        await e.Expenses.RecordAsync(day, cat, 300m, e.Cash);

        var rows = await e.Reports.GetDailyTreasurySummaryAsync(day);

        var cash = rows.Single(r => r.MethodId == e.Cash);
        cash.ReceiptsIn.Piastres.ShouldBe(50000);
        cash.ExpensesOut.Piastres.ShouldBe(30000);
        cash.Net.Piastres.ShouldBe(20000);
    }

    [Fact]
    public async Task T_RPT_06a_profit_uses_the_cost_recorded_on_the_sale_movement()
    {
        await using var e = await Env.CreateAsync();
        await e.BuyAndSellAsync(10m, 6m, 4m, 10m); // cost 6, price 10, profit 4 per unit

        var report = await e.Reports.GetSalesAndProfitAsync(new DateOnly(2026, 11, 27), new DateOnly(2026, 11, 27));

        report.TotalRevenue.Piastres.ShouldBe(4000);
        report.TotalCost.Piastres.ShouldBe(2400);
        report.GrossProfit.Piastres.ShouldBe(1600);
        var item = report.ByItem.Single();
        item.Profit.Piastres.ShouldBe(1600); // 4 per unit x 4 units
        item.MarginFraction.ShouldNotBeNull(); item.MarginFraction.Value.ShouldBe(0.4, 0.001);
    }

    [Fact]
    public async Task Stock_valuation_replays_quantity_average_and_value()
    {
        await using var e = await Env.CreateAsync();
        await e.BuyAndSellAsync(10m, 6m, 4m, 10m); // 6 left @ 6

        var rows = await e.Reports.GetStockValuationAsync(e.Warehouse);

        var row = rows.Single(r => r.ProductId == e.Product);
        row.OnHand.Thousandths.ShouldBe(6000);
        row.AverageCost!.Value.Piastres.ShouldBe(600);
        row.StockValue.Piastres.ShouldBe(3600);
        row.CostUnknown.ShouldBeFalse();
    }

    [Fact]
    public async Task Low_stock_lists_products_below_their_minimum()
    {
        await using var e = await Env.CreateAsync();
        await e.Catalog.SetProductMinStockAsync(e.Product, 10m);
        await e.BuyAndSellAsync(10m, 6m, 4m, 10m); // 6 on hand, min 10

        var rows = await e.Reports.GetLowStockAsync();

        var row = rows.Single(r => r.ProductId == e.Product);
        row.OnHand.Thousandths.ShouldBe(6000);
        row.MinStock.Thousandths.ShouldBe(10000);
    }

    [Fact]
    public async Task Top_items_orders_by_sold_quantity()
    {
        await using var e = await Env.CreateAsync();
        var unit = (await e.Ctx.Units.FirstAsync()).Id;
        var other = await e.Catalog.CreateProductAsync("P2", "كاوتش", unit);
        await TestStock.SeedAsync(e.Ctx, other);
        var otherPu = (await e.Ctx.Products.Include(p => p.Units).FirstAsync(p => p.Id == other)).Units.First().Id;

        await e.BuyAndSellAsync(10m, 6m, 2m, 10m); // product 1: 2 sold
        var pb = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            new DateOnly(2026, 11, 27), e.Supplier, null, e.Warehouse, null, null,
            [new InvoiceLineInput(other, otherPu, 5m, 8m)]));
        await e.Purchase.PostAsync(pb);
        var s = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            new DateOnly(2026, 11, 27), e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(other, otherPu, 5m, 20m)]));
        await e.Sales.PostAsync(s, new PostSalesOptions()); // product 2: 5 sold (untracked stock)

        var rows = await e.Reports.GetTopItemsAsync(new DateOnly(2026, 11, 27), new DateOnly(2026, 11, 27));

        rows.Count.ShouldBe(2);
        rows[0].ProductId.ShouldBe(other);
        rows[0].QuantitySold.Thousandths.ShouldBe(5000);
        rows[1].ProductId.ShouldBe(e.Product);
    }
}

public class Def95Tests
{
    [Fact]
    public async Task DEF_95_unknown_cost_revenue_is_separate_and_arithmetic_always_holds()
    {
        await using var e = await ReportTests.Env.CreateAsync();
        await e.BuyAndSellAsync(10m, 6m, 4m, 10m); // known: revenue 40, cost 24, profit 16

        // unknown-cost item: sell a product that never had a costed movement
        var unit = (await e.Ctx.Units.FirstAsync()).Id;
        var nocost = await e.Catalog.CreateProductAsync("P9", "بدون تكلفة", unit);
        await TestStock.SeedAsync(e.Ctx, nocost);
        var nocostPu = (await e.Ctx.Products.Include(p => p.Units).FirstAsync(p => p.Id == nocost)).Units.First().Id;
        var s = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            new DateOnly(2026, 11, 27), e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(nocost, nocostPu, 2m, 25m)])); // no costed movement exists for it
        await e.Sales.PostAsync(s, new PostSalesOptions());

        var report = await e.Reports.GetSalesAndProfitAsync(new DateOnly(2026, 11, 27), new DateOnly(2026, 11, 27));

        report.TotalRevenue.Piastres.ShouldBe(4000);   // known only
        report.TotalCost.Piastres.ShouldBe(2400);
        report.GrossProfit.Piastres.ShouldBe(1600);
        (report.TotalRevenue.Piastres - report.TotalCost.Piastres).ShouldBe(report.GrossProfit.Piastres);
        report.UnknownCostRevenue.Piastres.ShouldBe(5000);
        report.ByItem.Single(r => r.ProductId == nocost).CostUnknown.ShouldBeTrue();
    }
}
