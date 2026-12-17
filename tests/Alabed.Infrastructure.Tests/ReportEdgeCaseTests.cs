using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Services;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>
/// v25 report edge cases: every report must behave sanely with zero rows (fresh database and
/// master-data-only database), with exactly one posted document, and with empty or reversed
/// date ranges. Nothing may throw; zero means zero; a reversed range means no rows.
/// </summary>
public class ReportEdgeCaseTests
{
    private static (AlabedDbContext Ctx, SqliteConnection Conn) CreateContext()
    {
        var conn = new SqliteConnection("Data Source=:memory:");
        conn.Open();
        var ctx = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(conn).Options);
        ctx.Database.EnsureCreated();
        return (ctx, conn);
    }

    private sealed class Rig : IDisposable
    {
        public readonly SqliteConnection Conn;
        public readonly AlabedDbContext Ctx;
        public readonly FixedClock Clock = new(new DateTime(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc));
        public readonly CatalogService Catalog;
        public readonly SalesInvoiceService Sales;
        public readonly PartyLedgerService Ledger;
        public readonly TreasuryJournalService Treasury;
        public readonly ReportsService Reports;
        public readonly DashboardService Dashboard;
        public readonly IStockRepository Stock;
        public readonly Guid Unit, Wh, Cash, Bank, Customer, Supplier, Product, ProductUnit;

        public Rig(bool masterData)
        {
            (Ctx, Conn) = CreateContext();
            ICatalogRepository cat = new CatalogRepository(Ctx);
            ISettingsRepository set = new SettingsRepository(Ctx);
            IUnitOfWork uow = new UnitOfWork(Ctx);
            var seq = new DocumentSequenceRepository(Ctx);
            var sales = new SalesInvoiceRepository(Ctx);
            var pur = new PurchaseInvoiceRepository(Ctx);
            var pays = new PartyPaymentRepository(Ctx);
            Stock = new StockRepository(Ctx);
            var srets = new SalesReturnRepository(Ctx);
            var prets = new PurchaseReturnRepository(Ctx);
            var expenses = new ExpenseRepository(Ctx);
            var incomes = new IncomeVoucherRepository(Ctx);
            var cheques = new ChequeRepository(Ctx);
            var transfers = new TreasuryTransferRepository(Ctx);

            Catalog = new CatalogService(cat, uow);
            var settings = new SettingsService(set, uow);
            Sales = new SalesInvoiceService(sales, pur, cat, Stock, seq, pays, set, uow, Clock, salesReturns: srets);
            Ledger = new PartyLedgerService(cat, sales, pur, pays, salesReturns: srets, purchaseReturns: prets);
            Treasury = new TreasuryJournalService(pays, expenses, incomes, transfers);
            Reports = new ReportsService(cat, sales, pur, pays, expenses, cheques, Stock, Ledger,
                incomes, transfers, salesReturns: srets);
            Dashboard = new DashboardService(cat, sales, pays, cheques, Treasury, Reports, Clock);

            if (!masterData) return;
            settings.SetTrackInventoryAsync(true).GetAwaiter().GetResult();
            Unit = Catalog.CreateUnitAsync("قطعة").GetAwaiter().GetResult();
            Wh = Catalog.CreateWarehouseAsync("الرئيسي").GetAwaiter().GetResult();
            Cash = Catalog.CreatePaymentMethodAsync("نقدي").GetAwaiter().GetResult();
            Bank = Catalog.CreatePaymentMethodAsync("بنك", isCash: false).GetAwaiter().GetResult();
            Customer = Catalog.CreatePartyAsync("C1", "عادل", PartyType.Customer).GetAwaiter().GetResult();
            Supplier = Catalog.CreatePartyAsync("S1", "المورد", PartyType.Supplier).GetAwaiter().GetResult();
            Product = Catalog.CreateProductAsync("P-A", "بلية", Unit).GetAwaiter().GetResult();
            ProductUnit = Ctx.Set<Alabed.Domain.Entities.Products.ProductUnit>().Single(u => u.ProductId == Product).Id;
        }

        public void Dispose()
        {
            Ctx.Dispose();
            Conn.Dispose();
        }

        public Task AddOpeningStockAsync(decimal qty = 100m, long costPiastres = 150) =>
            Stock.AddMovementAsync(new Alabed.Domain.Entities.Stock.StockMovement(
                Product, Wh, null, Quantity.FromUnits(qty), Money.FromPiastres(costPiastres),
                StockMovementType.OpeningBalance,
                DocumentKind.OpeningBalance, Product, Clock.UtcNow, Clock.UtcNow));
    }

    private static readonly DateOnly D0 = new(2026, 11, 1);

    private static async Task AssertAllReportsEmptyAsync(Rig rig, string because)
    {
        var salesProfit = await rig.Reports.GetSalesAndProfitAsync(D0, D0.AddDays(30));
        salesProfit.TotalRevenue.Piastres.ShouldBe(0, because);
        salesProfit.TotalCost.Piastres.ShouldBe(0, because);
        salesProfit.GrossProfit.Piastres.ShouldBe(0, because);
        salesProfit.UnknownCostRevenue.Piastres.ShouldBe(0, because);
        salesProfit.ByItem.ShouldBeEmpty(because);

        var purchases = await rig.Reports.GetPurchasesAsync(D0, D0.AddDays(30));
        purchases.GrandTotal.Piastres.ShouldBe(0, because);
        purchases.ByItem.ShouldBeEmpty(because);
        purchases.BySupplier.ShouldBeEmpty(because);

        var aging = await rig.Reports.GetDebtAgingAsync(D0.AddDays(30));
        aging.Rows.ShouldBeEmpty(because);
        aging.CustomerTotals.Days0To30.Piastres.ShouldBe(0, because);
        aging.SupplierTotals.Over90.Piastres.ShouldBe(0, because);

        (await rig.Reports.GetStockValuationAsync()).ShouldBeEmpty(because);
        (await rig.Reports.GetItemMovementsAsync(rig.Product)).ShouldBeEmpty(because);

        var incomeStatement = await rig.Reports.GetIncomeStatementAsync(D0, D0.AddDays(30));
        incomeStatement.Revenue.Piastres.ShouldBe(0, because);
        incomeStatement.NetProfit.Piastres.ShouldBe(0, because);

        var balanceSheet = await rig.Reports.GetBalanceSheetAsync(D0.AddDays(30));
        balanceSheet.TotalAssets.Piastres.ShouldBe(0, because);
        balanceSheet.TotalLiabilities.Piastres.ShouldBe(0, because);
        balanceSheet.Equity.Piastres.ShouldBe(0, because);

        (await rig.Reports.GetExpiringBatchesAsync(D0.AddDays(30))).ShouldBeEmpty(because);
        (await rig.Reports.GetDueInstallmentsAsync(D0.AddDays(30))).ShouldBeEmpty(because);
        (await rig.Reports.GetLowStockAsync()).ShouldBeEmpty(because);
        (await rig.Reports.GetTopItemsAsync(D0, D0.AddDays(30))).ShouldBeEmpty(because);

        var statement = await rig.Reports.GetPartyStatementAsync(rig.Customer);
        statement.Statement.Entries.ShouldBeEmpty(because);
        statement.Statement.FinalBalance.Piastres.ShouldBe(0, because);
        statement.PendingIncomingCheques.Piastres.ShouldBe(0, because);

        var treasury = await rig.Reports.GetDailyTreasurySummaryAsync(D0);
        foreach (var row in treasury)
        {
            row.ReceiptsIn.Piastres.ShouldBe(0, because);
            row.PaymentsOut.Piastres.ShouldBe(0, because);
            row.Net.Piastres.ShouldBe(0, because);
        }

        var tiles = await rig.Dashboard.GetAsync();
        tiles.TodaySales.Piastres.ShouldBe(0, because);
        tiles.TodayReceipts.Piastres.ShouldBe(0, because);
        tiles.CashInDrawer.Piastres.ShouldBe(0, because);
        tiles.TopDebtors.ShouldBeEmpty(because);
        tiles.IncomingChequesDueThisWeek.Piastres.ShouldBe(0, because);
        tiles.IncomingChequesOverdue.Piastres.ShouldBe(0, because);

        (await rig.Ledger.GetBalanceAsync(rig.Customer)).Piastres.ShouldBe(0, because);
        (await rig.Treasury.GetBalanceAsync(rig.Cash)).Piastres.ShouldBe(0, because);
    }

    [Fact]
    public async Task All_reports_are_empty_and_do_not_throw_on_a_database_with_only_master_data()
    {
        using var rig = new Rig(masterData: true);
        await AssertAllReportsEmptyAsync(rig, "no documents posted yet");
    }

    [Fact]
    public async Task Reports_do_not_throw_on_a_completely_empty_database()
    {
        using var rig = new Rig(masterData: false);
        // Unknown ids stand in for parties/products: lookups must degrade to empty, not throw.
        var from = D0; var to = D0.AddDays(30);
        (await rig.Reports.GetSalesAndProfitAsync(from, to)).ByItem.ShouldBeEmpty();
        (await rig.Reports.GetPurchasesAsync(from, to)).ByItem.ShouldBeEmpty();
        (await rig.Reports.GetDebtAgingAsync(to)).Rows.ShouldBeEmpty();
        (await rig.Reports.GetStockValuationAsync()).ShouldBeEmpty();
        (await rig.Reports.GetItemMovementsAsync(Guid.NewGuid())).ShouldBeEmpty();
        (await rig.Reports.GetIncomeStatementAsync(from, to)).NetProfit.Piastres.ShouldBe(0);
        (await rig.Reports.GetBalanceSheetAsync(to)).TotalAssets.Piastres.ShouldBe(0);
        (await rig.Reports.GetExpiringBatchesAsync(to)).ShouldBeEmpty();
        (await rig.Reports.GetDueInstallmentsAsync(to)).ShouldBeEmpty();
        (await rig.Reports.GetLowStockAsync()).ShouldBeEmpty();
        (await rig.Reports.GetTopItemsAsync(from, to)).ShouldBeEmpty();
        (await rig.Reports.GetDailyTreasurySummaryAsync(from)).ShouldBeEmpty();
        (await rig.Reports.GetPartyStatementAsync(Guid.NewGuid())).Statement.FinalBalance.Piastres.ShouldBe(0);
        var tiles = await rig.Dashboard.GetAsync();
        tiles.TodaySales.Piastres.ShouldBe(0);
        tiles.CashInDrawer.Piastres.ShouldBe(0);
    }

    [Fact]
    public async Task One_document_gives_exactly_one_row_where_a_row_is_expected()
    {
        using var rig = new Rig(masterData: true);
        await rig.AddOpeningStockAsync();
        var id = await rig.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            rig.Clock.Today, rig.Customer, null, rig.Wh, null, null,
            [new InvoiceLineInput(rig.Product, rig.ProductUnit, 2m, 10.00m)]));
        await rig.Sales.PostAsync(id, new PostSalesOptions());

        var salesProfit = await rig.Reports.GetSalesAndProfitAsync(rig.Clock.Today, rig.Clock.Today);
        salesProfit.TotalRevenue.Piastres.ShouldBe(2000);
        salesProfit.ByItem.Count.ShouldBe(1);
        salesProfit.ByItem[0].ProductId.ShouldBe(rig.Product);

        var aging = await rig.Reports.GetDebtAgingAsync(rig.Clock.Today);
        aging.Rows.Count.ShouldBe(1);
        aging.Rows[0].Outstanding.Piastres.ShouldBe(2000);

        var statement = await rig.Reports.GetPartyStatementAsync(rig.Customer);
        statement.Statement.Entries.Count.ShouldBe(1);
        statement.Statement.FinalBalance.Piastres.ShouldBe(2000);

        var incomeStatement = await rig.Reports.GetIncomeStatementAsync(rig.Clock.Today, rig.Clock.Today);
        incomeStatement.Revenue.Piastres.ShouldBe(2000);
        incomeStatement.CostOfGoodsSold.Piastres.ShouldBe(300); // 2 units at the 1.50 opening cost
        incomeStatement.NetProfit.Piastres.ShouldBe(1700);

        var balanceSheet = await rig.Reports.GetBalanceSheetAsync(rig.Clock.Today);
        balanceSheet.CustomerReceivables.Piastres.ShouldBe(2000);
        balanceSheet.Inventory.Piastres.ShouldBe(14700); // 98 units left at the 1.50 opening cost
        balanceSheet.TotalAssets.Piastres.ShouldBe(16700);
        balanceSheet.Equity.Piastres.ShouldBe(16700);

        (await rig.Reports.GetTopItemsAsync(rig.Clock.Today, rig.Clock.Today)).Count.ShouldBe(1);
        (await rig.Reports.GetItemMovementsAsync(rig.Product)).Count.ShouldBe(2); // opening balance + sale issue
        (await rig.Reports.GetStockValuationAsync()).Count.ShouldBe(1);

        var tiles = await rig.Dashboard.GetAsync();
        tiles.TodaySales.Piastres.ShouldBe(2000);
        tiles.TopDebtors.Count.ShouldBe(1);
        tiles.TopDebtors[0].Outstanding.Piastres.ShouldBe(2000);
    }

    [Fact]
    public async Task Empty_and_reversed_date_ranges_return_nothing_and_do_not_throw()
    {
        using var rig = new Rig(masterData: true);
        await rig.AddOpeningStockAsync();
        var id = await rig.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            rig.Clock.Today, rig.Customer, null, rig.Wh, null, null,
            [new InvoiceLineInput(rig.Product, rig.ProductUnit, 2m, 10.00m)]));
        await rig.Sales.PostAsync(id, new PostSalesOptions());

        // A range entirely before the document: nothing.
        var pastFrom = rig.Clock.Today.AddDays(-30); var pastTo = rig.Clock.Today.AddDays(-1);
        (await rig.Reports.GetSalesAndProfitAsync(pastFrom, pastTo)).TotalRevenue.Piastres.ShouldBe(0);
        (await rig.Reports.GetPurchasesAsync(pastFrom, pastTo)).GrandTotal.Piastres.ShouldBe(0);
        (await rig.Reports.GetIncomeStatementAsync(pastFrom, pastTo)).NetProfit.Piastres.ShouldBe(0);
        (await rig.Reports.GetTopItemsAsync(pastFrom, pastTo)).ShouldBeEmpty();
        (await rig.Reports.GetPartyStatementAsync(rig.Customer, pastFrom, pastTo))
            .Statement.Entries.ShouldBeEmpty();
        (await rig.Reports.GetDailyTreasurySummaryAsync(pastTo))
            .ShouldAllBe(r => r.Net.Piastres == 0);

        // A reversed range (from > to): empty, never an exception, never the document.
        var from = rig.Clock.Today.AddDays(10); var to = rig.Clock.Today;
        (await rig.Reports.GetSalesAndProfitAsync(from, to)).TotalRevenue.Piastres.ShouldBe(0);
        (await rig.Reports.GetSalesAndProfitAsync(from, to)).ByItem.ShouldBeEmpty();
        (await rig.Reports.GetPurchasesAsync(from, to)).ByItem.ShouldBeEmpty();
        (await rig.Reports.GetIncomeStatementAsync(from, to)).NetProfit.Piastres.ShouldBe(0);
        (await rig.Reports.GetTopItemsAsync(from, to)).ShouldBeEmpty();
        (await rig.Reports.GetPartyStatementAsync(rig.Customer, from, to))
            .Statement.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task Credit_sale_not_yet_due_does_not_break_aging_buckets()
    {
        using var rig = new Rig(masterData: true);
        await rig.AddOpeningStockAsync();
        var id = await rig.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            rig.Clock.Today, rig.Customer, null, rig.Wh,
            rig.Clock.Today.AddDays(30), null, // due a month from now
            [new InvoiceLineInput(rig.Product, rig.ProductUnit, 1m, 50.00m)]));
        await rig.Sales.PostAsync(id, new PostSalesOptions());

        var aging = await rig.Reports.GetDebtAgingAsync(rig.Clock.Today);
        aging.Rows.Count.ShouldBe(1);
        aging.Rows[0].Outstanding.Piastres.ShouldBe(5000);
        // Not yet due: must not land in any past-due bucket.
        aging.CustomerTotals.Days31To60.Piastres.ShouldBe(0);
        aging.CustomerTotals.Days61To90.Piastres.ShouldBe(0);
        aging.CustomerTotals.Over90.Piastres.ShouldBe(0);
    }
}
