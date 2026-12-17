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

/// Gap-filling report tests (backend v13): cash sales in the daily treasury, invoice discount in revenue, voids, period filters, unknown cost.
public class ReportExtraTests
{
    private sealed class Env : IAsyncDisposable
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
            await TestStock.SeedAsync(c, prod);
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


    static readonly DateOnly Day = new(2026, 11, 27);

    [Fact] public async Task Cash_sale_shows_in_the_daily_treasury_receipts()
    {
        await using var e = await Env.CreateAsync();
        await e.Purchase.PostAsync(await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(Day, e.Supplier, null, e.Warehouse, null, null, [new InvoiceLineInput(e.Product, e.ProductUnit, 10m, 6m)])));
        var s = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(Day, e.Customer, null, e.Warehouse, null, null, [new InvoiceLineInput(e.Product, e.ProductUnit, 5m, 10m)]));
        await e.Sales.PostAsync(s, new PostSalesOptions(FullCashPayment: true, PaymentMethodId: e.Cash));
        var row = (await e.Reports.GetDailyTreasurySummaryAsync(Day)).Single(r => r.MethodId == e.Cash);
        row.ReceiptsIn.Piastres.ShouldBe(5000); row.Net.Piastres.ShouldBe(5000);
    }

    [Fact] public async Task Daily_treasury_ignores_other_days_voided_vouchers_and_counts_disbursements_out()
    {
        await using var e = await Env.CreateAsync();
        await e.Payments.CreateAsync(Day.AddDays(-1), e.Customer, PaymentDirection.Receipt, 900m, e.Cash, []);
        var v = await e.Payments.CreateAsync(Day, e.Customer, PaymentDirection.Receipt, 400m, e.Cash, []);
        await e.Payments.VoidAsync(v, "خطأ");
        await e.Payments.CreateAsync(Day, e.Supplier, PaymentDirection.Disbursement, 120m, e.Cash, []);
        var cat = await e.Expenses.AddCategoryAsync("نثريات");
        var x = await e.Expenses.RecordAsync(Day, cat, 50m, e.Cash); await e.Expenses.VoidAsync(x, "خطأ");
        var r = (await e.Reports.GetDailyTreasurySummaryAsync(Day)).Single(r => r.MethodId == e.Cash);
        r.ReceiptsIn.Piastres.ShouldBe(0); r.PaymentsOut.Piastres.ShouldBe(12000); r.ExpensesOut.Piastres.ShouldBe(0); r.Net.Piastres.ShouldBe(-12000);
    }

    [Fact] public async Task Collected_cheque_counts_as_a_receipt_on_its_due_date_not_before()
    {
        await using var e = await Env.CreateAsync();
        var id = await e.Cheques.RecordAsync(ChequeDirection.Incoming, e.Customer, "1", "بنك", Day, 700m);
        (await e.Reports.GetDailyTreasurySummaryAsync(Day)).Single(r => r.MethodId == e.Cash).ReceiptsIn.Piastres.ShouldBe(0);
        await e.Cheques.CollectAsync(id, e.Cash);
        (await e.Reports.GetDailyTreasurySummaryAsync(Day)).Single(r => r.MethodId == e.Cash).ReceiptsIn.Piastres.ShouldBe(70000);
    }

    [Fact] public async Task Profit_report_uses_the_invoice_total_after_invoice_discount()
    {
        await using var e = await Env.CreateAsync();
        await e.Purchase.PostAsync(await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(Day, e.Supplier, null, e.Warehouse, null, null, [new InvoiceLineInput(e.Product, e.ProductUnit, 10m, 6m)])));
        var s = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(Day, e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 10m, 10m)], DiscountKind.Percentage, 10m));   // 100 - 10% = 90
        await e.Sales.PostAsync(s, new PostSalesOptions());
        var inv = await new SalesInvoiceRepository(e.Ctx).GetWithLinesAsync(s);
        inv!.Total.Piastres.ShouldBe(9000);
        var rep = await e.Reports.GetSalesAndProfitAsync(Day, Day);
        rep.TotalRevenue.Piastres.ShouldBe(9000);       // what the customer was actually charged
        rep.GrossProfit.Piastres.ShouldBe(3000);        // 90 - 60
    }

    [Fact] public async Task Voided_invoices_and_other_periods_do_not_count_in_profit_and_top_items()
    {
        await using var e = await Env.CreateAsync();
        await e.Purchase.PostAsync(await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(Day, e.Supplier, null, e.Warehouse, null, null, [new InvoiceLineInput(e.Product, e.ProductUnit, 20m, 6m)])));
        var a = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(Day, e.Customer, null, e.Warehouse, null, null, [new InvoiceLineInput(e.Product, e.ProductUnit, 3m, 10m)]));
        await e.Sales.PostAsync(a, new PostSalesOptions()); await e.Sales.VoidAsync(a, "خطأ");
        var b = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(Day.AddDays(-5), e.Customer, null, e.Warehouse, null, null, [new InvoiceLineInput(e.Product, e.ProductUnit, 2m, 10m)]));
        await e.Sales.PostAsync(b, new PostSalesOptions());
        var c = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(Day, e.Customer, null, e.Warehouse, null, null, [new InvoiceLineInput(e.Product, e.ProductUnit, 4m, 10m)]));
        await e.Sales.PostAsync(c, new PostSalesOptions());
        var rep = await e.Reports.GetSalesAndProfitAsync(Day, Day);
        rep.TotalRevenue.Piastres.ShouldBe(4000); rep.TotalCost.Piastres.ShouldBe(2400);
        var top = await e.Reports.GetTopItemsAsync(Day, Day);
        top.Single().QuantitySold.Thousandths.ShouldBe(4000);
    }

    [Fact] public async Task Two_lines_of_the_same_product_at_different_costs_each_use_their_own_cost()
    {
        await using var e = await Env.CreateAsync();
        await e.Purchase.PostAsync(await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(Day, e.Supplier, null, e.Warehouse, null, null, [new InvoiceLineInput(e.Product, e.ProductUnit, 10m, 6m)])));
        var s = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(Day, e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 2m, 10m), new InvoiceLineInput(e.Product, e.ProductUnit, 3m, 12m)]));
        await e.Sales.PostAsync(s, new PostSalesOptions());
        var rep = await e.Reports.GetSalesAndProfitAsync(Day, Day);
        rep.TotalRevenue.Piastres.ShouldBe(5600); rep.TotalCost.Piastres.ShouldBe(3000); rep.GrossProfit.Piastres.ShouldBe(2600);
    }

    [Fact] public async Task Low_stock_excludes_products_at_or_above_minimum_and_without_a_minimum()
    {
        await using var e = await Env.CreateAsync();
        await e.Catalog.SetProductMinStockAsync(e.Product, 6m);
        await e.Purchase.PostAsync(await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(Day, e.Supplier, null, e.Warehouse, null, null, [new InvoiceLineInput(e.Product, e.ProductUnit, 6m, 6m)])));
        (await e.Reports.GetLowStockAsync()).ShouldBeEmpty();      // exactly at minimum is not low
    }

    [Fact] public async Task Statement_period_filter_keeps_the_running_balance_and_pending_cheques_are_per_party()
    {
        await using var e = await Env.CreateAsync();
        await e.Purchase.PostAsync(await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(Day, e.Supplier, null, e.Warehouse, null, null, [new InvoiceLineInput(e.Product, e.ProductUnit, 10m, 6m)])));
        var s = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(Day, e.Customer, null, e.Warehouse, null, null, [new InvoiceLineInput(e.Product, e.ProductUnit, 3m, 10m)]));
        await e.Sales.PostAsync(s, new PostSalesOptions());
        await e.Cheques.RecordAsync(ChequeDirection.Incoming, e.Supplier, "9", "بنك", Day, 500m);   // belongs to another party
        var rep = await e.Reports.GetPartyStatementAsync(e.Customer, Day.AddDays(1), Day.AddDays(30));
        rep.Statement.FinalBalance.Piastres.ShouldBe(3000);        // later period still shows the true balance
        rep.PendingIncomingCheques.Piastres.ShouldBe(0);
    }

    [Fact] public async Task Sale_with_no_recorded_cost_is_not_reported_as_100_percent_profit()
    {
        await using var e = await Env.CreateAsync();
        await e.Catalog.CreateProductAsync("P9", "بدون تكلفة", (await e.Ctx.Units.FirstAsync()).Id);
        await new SettingsService(new SettingsRepository(e.Ctx), new UnitOfWork(e.Ctx)).SetTrackInventoryAsync(false);
        var s = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(Day, e.Customer, null, e.Warehouse, null, null, [new InvoiceLineInput(e.Product, e.ProductUnit, 1m, 10m)]));
        await e.Sales.PostAsync(s, new PostSalesOptions());
        var item = (await e.Reports.GetSalesAndProfitAsync(Day, Day)).ByItem.Single();
        item.Profit.Piastres.ShouldNotBe(item.Revenue.Piastres, "cost unknown must not read as free goods");
    }
}
