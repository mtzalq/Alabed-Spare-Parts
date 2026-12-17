using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Returns;
using Alabed.Domain.Entities.Stock;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>
/// Home-screen profit card (PTF): sales, returns, cost of goods sold and expenses for a period, the
/// equal-length period before it, and the change between them. The differences that matter are the ones
/// below: an empty period, a period holding only a return, an item with no recorded cost, an item sold at
/// a recorded zero cost, and a header discount on the invoice.
/// </summary>
public class ProfitSummaryTests
{
    private sealed class Rig : IAsyncDisposable
    {
        public readonly SqliteConnection Conn;
        public readonly AlabedDbContext C;
        public readonly FixedClock Clock = new(new DateTime(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc));
        public readonly CatalogService Catalog;
        public readonly SalesInvoiceService Sales;
        public readonly SalesReturnService Returns;
        public readonly ExpenseService Expenses;
        public readonly ReportsService Reports;
        public readonly ISalesInvoiceRepository Invoices;
        public readonly IStockRepository Stock;
        public readonly Guid Unit, Warehouse, Cash, Customer, Product, ProductUnit, KnownProduct, KnownProductUnit;

        public Rig()
        {
            Conn = new SqliteConnection("Data Source=:memory:");
            Conn.Open();
            C = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(Conn).Options);
            C.Database.EnsureCreated();

            ICatalogRepository cat = new CatalogRepository(C);
            ISettingsRepository set = new SettingsRepository(C);
            IUnitOfWork uow = new UnitOfWork(C);
            var seq = new DocumentSequenceRepository(C);
            Invoices = new SalesInvoiceRepository(C);
            var pur = new PurchaseInvoiceRepository(C);
            var pays = new PartyPaymentRepository(C);
            Stock = new StockRepository(C);
            var rets = new SalesReturnRepository(C);
            var exps = new ExpenseRepository(C);
            var cats = new ExpenseCategoryRepository(C);
            var cheques = new ChequeRepository(C);

            Catalog = new CatalogService(cat, uow);
            var settings = new SettingsService(set, uow);
            settings.SetTrackInventoryAsync(true).GetAwaiter().GetResult();
            Sales = new SalesInvoiceService(Invoices, pur, cat, Stock, seq, pays, set, uow, Clock, salesReturns: rets);
            Returns = new SalesReturnService(rets, Invoices, cat, Stock, seq, pays, set, uow, Clock);
            Expenses = new ExpenseService(exps, cats, cat, seq, uow, Clock);
            var ledger = new PartyLedgerService(cat, Invoices, pur, pays, salesReturns: rets);
            Reports = new ReportsService(cat, Invoices, pur, pays, exps, cheques, Stock, ledger, salesReturns: rets);

            Unit = Catalog.CreateUnitAsync("قطعة").GetAwaiter().GetResult();
            Warehouse = Catalog.CreateWarehouseAsync("الرئيسي").GetAwaiter().GetResult();
            Cash = Catalog.CreatePaymentMethodAsync("نقدي").GetAwaiter().GetResult();
            Customer = Catalog.CreatePartyAsync("C1", "عميل", PartyType.Customer).GetAwaiter().GetResult();
            Product = Catalog.CreateProductAsync("P1", "بلية", Unit).GetAwaiter().GetResult();
            ProductUnit = C.Set<Domain.Entities.Products.ProductUnit>().Single(u => u.ProductId == Product).Id;
            KnownProduct = Catalog.CreateProductAsync("P2", "سير", Unit).GetAwaiter().GetResult();
            KnownProductUnit = C.Set<Domain.Entities.Products.ProductUnit>().Single(u => u.ProductId == KnownProduct).Id;
        }

        /// <summary>Opening stock for a product; a null cost is the "cost never recorded" case (PO-10).</summary>
        public Task OpenAsync(Guid product, decimal units, long? costPiastres)
        {
            var at = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            return Stock.AddMovementAsync(new StockMovement(
                product, Warehouse, null, Quantity.FromUnits(units),
                costPiastres is { } cost ? Money.FromPiastres(cost) : null,
                StockMovementType.OpeningBalance, DocumentKind.OpeningBalance, product, at, at));
        }

        public async Task<Guid> SellAsync(
            DateOnly date, decimal qty, decimal price, Guid? product = null, decimal headerDiscountPercent = 0m)
        {
            var id = await Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
                date, Customer, null, Warehouse, null, null,
                [new InvoiceLineInput(product ?? Product, UnitFor(product), qty, price)],
                InvoiceDiscountKind: headerDiscountPercent > 0 ? DiscountKind.Percentage : DiscountKind.None,
                InvoiceDiscountValue: headerDiscountPercent));
            await Sales.PostAsync(id, new PostSalesOptions());
            return id;
        }

        /// <summary>One invoice, two lines (an uncosted item and a costed one) under a header discount.</summary>
        public async Task<Guid> SellMixedAsync(DateOnly date, decimal uncostedQty, decimal uncostedPrice,
            decimal costedQty, decimal costedPrice, decimal headerDiscountPercent)
        {
            var id = await Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
                date, Customer, null, Warehouse, null, null,
                [
                    new InvoiceLineInput(Product, ProductUnit, uncostedQty, uncostedPrice),
                    new InvoiceLineInput(KnownProduct, KnownProductUnit, costedQty, costedPrice),
                ],
                InvoiceDiscountKind: DiscountKind.Percentage, InvoiceDiscountValue: headerDiscountPercent));
            await Sales.PostAsync(id, new PostSalesOptions());
            return id;
        }

        public Guid UnitFor(Guid? product) =>
            product is null || product == Product ? ProductUnit : KnownProductUnit;

        public async Task<Guid> ReturnAsync(DateOnly date, Guid invoiceId, decimal qty, Guid? product = null)
        {
            var invoice = (await Invoices.GetWithLinesAsync(invoiceId))!;
            var line = invoice.Lines.First(l => l.ProductId == (product ?? Product));
            var id = await Returns.CreateDraftAsync(new CreateSalesReturnInput(
                date, Customer, null, invoiceId, null,
                [new SalesReturnLineInput(line.Id, line.ProductId, line.ProductUnitId, qty, null)]));
            await Returns.PostAsync(id, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع"));
            return id;
        }

        public async Task RecordExpenseAsync(DateOnly date, decimal amount)
        {
            var category = await Expenses.AddCategoryAsync("إيجار");
            await Expenses.RecordAsync(date, category, amount, Cash);
        }

        public async ValueTask DisposeAsync()
        {
            await C.DisposeAsync();
            Conn.Dispose();
        }
    }

    private static readonly DateOnly Nov1 = new(2026, 11, 1);
    private static readonly DateOnly Nov30 = new(2026, 11, 30);

    [Fact]
    public async Task Empty_period_is_all_zeroes_with_no_change_to_compare()
    {
        await using var rig = new Rig();

        var summary = await rig.Reports.GetProfitSummaryAsync(Nov1, Nov30);

        summary.Current.From.ShouldBe(Nov1);
        summary.Current.To.ShouldBe(Nov30);
        summary.Current.Sales.Piastres.ShouldBe(0);
        summary.Current.Returns.Piastres.ShouldBe(0);
        summary.Current.CostOfGoodsSold.Piastres.ShouldBe(0);
        summary.Current.Expenses.Piastres.ShouldBe(0);
        summary.Current.NetProfit.Piastres.ShouldBe(0);
        summary.Current.UnknownCostCount.ShouldBe(0);
        summary.Current.UnknownCostSales.Piastres.ShouldBe(0);
        // The previous window is the same length and sits immediately before the period.
        summary.Previous.From.ShouldBe(new DateOnly(2026, 10, 2));
        summary.Previous.To.ShouldBe(new DateOnly(2026, 10, 31));
        summary.Previous.NetProfit.Piastres.ShouldBe(0);
        summary.NetProfitChangePercent.ShouldBeNull();
        summary.SalesChangePercent.ShouldBeNull();
        summary.OtherIncome.Piastres.ShouldBe(0);
    }

    [Fact]
    public async Task A_period_holding_only_a_return_shows_the_margin_it_gives_back()
    {
        await using var rig = new Rig();
        await rig.OpenAsync(rig.Product, 100m, costPiastres: 150); // 1.50 a unit

        var invoice = await rig.SellAsync(new DateOnly(2026, 11, 10), qty: 3m, price: 10m);
        var sold = await rig.Reports.GetProfitSummaryAsync(Nov1, Nov30);
        sold.Current.Sales.Piastres.ShouldBe(3000);
        sold.Current.CostOfGoodsSold.Piastres.ShouldBe(450);
        sold.Current.NetProfit.Piastres.ShouldBe(2550);

        // One unit comes back in December: no sales that month, the refund and the cost it restores.
        await rig.ReturnAsync(new DateOnly(2026, 12, 5), invoice, qty: 1m);
        var returned = await rig.Reports.GetProfitSummaryAsync(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31));

        returned.Current.Sales.Piastres.ShouldBe(0);
        returned.Current.Returns.Piastres.ShouldBe(1000);
        returned.Current.CostOfGoodsSold.Piastres.ShouldBe(-150);
        returned.Current.NetProfit.Piastres.ShouldBe(-850); // gives back the 10.00 refund minus the 1.50 cost
        // December's own previous window (31 days) is 31 Oct - 30 Nov and holds the sale.
        returned.Previous.From.ShouldBe(new DateOnly(2026, 10, 31));
        returned.Previous.To.ShouldBe(Nov30);
        returned.Previous.NetProfit.Piastres.ShouldBe(2550);
        returned.NetProfitChangePercent.ShouldBe(Math.Round((-850 - 2550) * 100d / 2550d, 2));
        returned.SalesChangePercent.ShouldBe(-100d);
    }

    [Fact]
    public async Task An_item_with_no_recorded_cost_is_set_aside_and_counted_not_read_as_pure_profit()
    {
        await using var rig = new Rig();
        await rig.OpenAsync(rig.Product, 100m, costPiastres: null); // cost never recorded

        await rig.SellAsync(new DateOnly(2026, 11, 10), qty: 2m, price: 10m);
        var summary = await rig.Reports.GetProfitSummaryAsync(Nov1, Nov30);

        summary.Current.Sales.Piastres.ShouldBe(2000);
        summary.Current.CostOfGoodsSold.Piastres.ShouldBe(0);
        summary.Current.UnknownCostCount.ShouldBe(1);
        summary.Current.UnknownCostLineCount.ShouldBe(1);
        summary.Current.UnknownCostSales.Piastres.ShouldBe(2000);
        summary.Current.NetProfit.Piastres.ShouldBe(0); // never 100% profit
        summary.Current.ZeroCostCount.ShouldBe(0);
    }

    [Fact]
    public async Task An_item_recorded_at_zero_cost_is_flagged_but_kept_in_the_arithmetic()
    {
        await using var rig = new Rig();
        await rig.OpenAsync(rig.Product, 100m, costPiastres: 0); // a recorded zero, not a missing cost

        await rig.SellAsync(new DateOnly(2026, 11, 10), qty: 2m, price: 10m);
        var summary = await rig.Reports.GetProfitSummaryAsync(Nov1, Nov30);

        summary.Current.Sales.Piastres.ShouldBe(2000);
        summary.Current.CostOfGoodsSold.Piastres.ShouldBe(0);
        summary.Current.UnknownCostCount.ShouldBe(0);
        summary.Current.UnknownCostSales.Piastres.ShouldBe(0);
        summary.Current.ZeroCostCount.ShouldBe(1);
        summary.Current.ZeroCostLineCount.ShouldBe(1);
        summary.Current.NetProfit.Piastres.ShouldBe(2000);
    }

    [Fact]
    public async Task A_header_discount_reaches_sales_and_the_uncosted_line_carries_only_its_own_share()
    {
        await using var rig = new Rig();
        await rig.OpenAsync(rig.Product, 100m, costPiastres: null);      // uncosted
        await rig.OpenAsync(rig.KnownProduct, 100m, costPiastres: 400);  // 4.00 a unit

        // 2 x 10.00 (uncosted) + 1 x 20.00 (costed) = 4000, less 10% header discount = 3600.
        await rig.SellMixedAsync(new DateOnly(2026, 11, 12), 2m, 10m, 1m, 20m, headerDiscountPercent: 10m);
        var summary = await rig.Reports.GetProfitSummaryAsync(Nov1, Nov30);

        summary.Current.Sales.Piastres.ShouldBe(3600);
        // The discount is spread over the lines: 4000 -> 3600 is 2000/2000 split by line value.
        summary.Current.UnknownCostSales.Piastres.ShouldBe(1800);
        summary.Current.UnknownCostCount.ShouldBe(1);
        summary.Current.CostOfGoodsSold.Piastres.ShouldBe(400);
        summary.Current.NetProfit.Piastres.ShouldBe(3600 - 0 - 400 - 0 - 1800);
        // The card's own subtraction lands on the figure it prints.
        (summary.Current.Sales - summary.Current.Returns - summary.Current.CostOfGoodsSold
            - summary.Current.Expenses - summary.Current.UnknownCostSales)
            .Piastres.ShouldBe(summary.Current.NetProfit.Piastres);
    }

    [Fact]
    public async Task Expenses_and_the_previous_period_change_come_out_of_the_same_period_rules()
    {
        await using var rig = new Rig();
        await rig.OpenAsync(rig.Product, 100m, costPiastres: 150);

        await rig.SellAsync(new DateOnly(2026, 10, 15), qty: 2m, price: 10m);   // previous window
        await rig.SellAsync(new DateOnly(2026, 11, 15), qty: 4m, price: 10m);   // this period
        await rig.RecordExpenseAsync(new DateOnly(2026, 11, 20), 5m);

        var summary = await rig.Reports.GetProfitSummaryAsync(Nov1, Nov30);

        summary.Current.Sales.Piastres.ShouldBe(4000);
        summary.Current.CostOfGoodsSold.Piastres.ShouldBe(600);
        summary.Current.Expenses.Piastres.ShouldBe(500);
        summary.Current.NetProfit.Piastres.ShouldBe(2900);
        summary.Previous.Sales.Piastres.ShouldBe(2000);
        summary.Previous.NetProfit.Piastres.ShouldBe(1700);
        summary.NetProfitChangePercent.ShouldBe(Math.Round((2900 - 1700) * 100d / 1700d, 2));
        summary.SalesChangePercent.ShouldBe(100d);
    }
}
