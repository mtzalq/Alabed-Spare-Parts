using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Payments;
using Alabed.Domain.Services;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>RPT-05 item movement, RPT-02 purchases by period, TRE-04 income vouchers, DSH-01 dashboard tiles.</summary>
public class BeyondBuild1Part2Tests
{
    private sealed record Env(
        AlabedDbContext Ctx, CatalogService Catalog, SalesInvoiceService Sales,
        PurchaseInvoiceService Purchase, PaymentService Payments, ReportsService Reports,
        IncomeVoucherService Incomes, DashboardService Dashboard, TreasuryJournalService Treasury,
        ExpenseService Expenses, ChequeService Cheques,
        Guid Warehouse, Guid Unit, Guid Customer, Guid Supplier, Guid Supplier2,
        Guid Product, Guid ProductUnit, Guid Cash, Guid Bank, Guid Category, FixedClock Clock);

    private static async Task<Env> CreateAsync()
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
        var expRepo = new ExpenseRepository(c); var chqRepo = new ChequeRepository(c);
        var incRepo = new IncomeVoucherRepository(c); var catRepo = new ExpenseCategoryRepository(c);
        var catalog = new CatalogService(cat, uow);
        var settings = new SettingsService(set, uow);
        await settings.SetTrackInventoryAsync(true);
        var salesSvc = new SalesInvoiceService(sales, pur, cat, stock, seq, pays, set, uow, clock);
        var purSvc = new PurchaseInvoiceService(pur, cat, stock, seq, set, uow, clock);
        var paySvc = new PaymentService(pays, sales, pur, seq, uow, clock);
        var treasury = new TreasuryJournalService(pays, expRepo, incRepo);
        var reports = new ReportsService(cat, sales, pur, pays, expRepo, chqRepo, stock,
            new PartyLedgerService(cat, sales, pur, pays), incRepo);
        var expenses = new ExpenseService(expRepo, catRepo, cat, seq, uow, clock);
        var incomes = new IncomeVoucherService(incRepo, catRepo, cat, seq, uow, clock);
        var chequeSvc = new ChequeService(chqRepo, cat, paySvc, uow, clock);
        var dashboard = new DashboardService(cat, sales, pays, chqRepo, treasury, reports, clock);

        var wh = await catalog.CreateWarehouseAsync("الرئيسي");
        var unit = await catalog.CreateUnitAsync("قطعة");
        var customer = await catalog.CreatePartyAsync("C1", "عميل", PartyType.Customer);
        var supplier = await catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        var supplier2 = await catalog.CreatePartyAsync("S2", "مورد تاني", PartyType.Supplier);
        var prod = await catalog.CreateProductAsync("P1", "بلية", unit);
        var pu = (await cat.GetProductWithUnitsAsync(prod))!.Units.First().Id;
        var cash = await catalog.CreatePaymentMethodAsync("نقدي", isCash: true);
        var bank = await catalog.CreatePaymentMethodAsync("تحويل", isCash: false);
        var category = await expenses.AddCategoryAsync("إيرادات متنوعة");

        return new Env(c, catalog, salesSvc, purSvc, paySvc, reports, incomes, dashboard, treasury,
            expenses, chequeSvc, wh, unit, customer, supplier, supplier2, prod, pu, cash, bank,
            category, clock);
    }

    private static async Task<Guid> SellAsync(Env e, DateOnly date, decimal price, DateOnly? dueDate = null)
    {
        var id = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            date, e.Customer, null, e.Warehouse, dueDate, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 1m, price)]));
        await e.Sales.PostAsync(id, new PostSalesOptions());
        return id;
    }

    private static async Task BuyAsync(Env e, DateOnly date, Guid supplier, decimal qty, decimal cost)
    {
        var id = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            date, supplier, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, qty, cost)]));
        await e.Purchase.PostAsync(id);
    }

    // ---------- RPT-05: item movement ----------

    [Fact]
    public async Task Item_movement_lists_every_movement_with_source_and_running_on_hand_T_RPT_05a()
    {
        var e = await CreateAsync();
        await BuyAsync(e, new DateOnly(2026, 11, 1), e.Supplier, 10m, 5m);
        await SellAsync(e, new DateOnly(2026, 11, 5), 8m);
        await BuyAsync(e, new DateOnly(2026, 11, 10), e.Supplier, 4m, 5m);

        var rows = await e.Reports.GetItemMovementsAsync(e.Product);

        rows.Count.ShouldBe(3);
        rows[0].MovementType.ShouldBe(StockMovementType.PurchaseReceipt);
        rows[0].RunningOnHand.Thousandths.ShouldBe(10000);
        rows[1].MovementType.ShouldBe(StockMovementType.SaleIssue);
        rows[1].BaseQuantity.Thousandths.ShouldBe(-1000);
        rows[1].RunningOnHand.Thousandths.ShouldBe(9000);
        rows[2].RunningOnHand.Thousandths.ShouldBe(13000);
        rows.ShouldAllBe(r => r.WarehouseName == "الرئيسي");
        rows[1].SourceDocType.ShouldBe(DocumentKind.SalesInvoice);
    }

    [Fact]
    public async Task Item_movement_filters_by_warehouse()
    {
        var e = await CreateAsync();
        var wh2 = await e.Catalog.CreateWarehouseAsync("الفرع");
        await BuyAsync(e, new DateOnly(2026, 11, 1), e.Supplier, 10m, 5m);
        var moveId = await e.Ctx.Warehouses.Where(w => w.Id == wh2).Select(w => w.Id).FirstAsync();

        var all = await e.Reports.GetItemMovementsAsync(e.Product);
        var filtered = await e.Reports.GetItemMovementsAsync(e.Product, moveId);

        all.Count.ShouldBe(1);
        filtered.ShouldBeEmpty();
    }

    // ---------- RPT-02: purchases by period ----------

    [Fact]
    public async Task Purchases_report_totals_by_item_and_supplier_within_the_period_T_RPT_02a()
    {
        var e = await CreateAsync();
        await BuyAsync(e, new DateOnly(2026, 11, 1), e.Supplier, 10m, 5m);    // 50
        await BuyAsync(e, new DateOnly(2026, 11, 3), e.Supplier2, 2m, 7m);    // 14
        await BuyAsync(e, new DateOnly(2026, 10, 1), e.Supplier, 100m, 5m);   // outside the range

        var report = await e.Reports.GetPurchasesAsync(new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30));

        report.GrandTotal.Piastres.ShouldBe(6400);
        report.ByItem.Count.ShouldBe(1);
        report.ByItem[0].Quantity.Thousandths.ShouldBe(12000);
        report.ByItem[0].Amount.Piastres.ShouldBe(6400);
        report.BySupplier.Count.ShouldBe(2);
        report.BySupplier[0].SupplierName.ShouldBe("مورد");
        report.BySupplier[0].Amount.Piastres.ShouldBe(5000);
        report.BySupplier[0].InvoiceCount.ShouldBe(1);
        report.BySupplier[1].Amount.Piastres.ShouldBe(1400);
    }

    // ---------- TRE-04: income vouchers ----------

    [Fact]
    public async Task Income_voucher_enters_the_treasury_journal_and_daily_summary_T_TRE_04a()
    {
        var e = await CreateAsync();
        await BuyAsync(e, new DateOnly(2026, 11, 1), e.Supplier, 10m, 5m);
        var voucherId = await e.Incomes.RecordAsync(
            new DateOnly(2026, 11, 27), e.Category, 30m, e.Cash, "بيع خردة");

        var journal = await e.Treasury.GetJournalAsync(e.Cash);
        journal.ShouldContain(r => r.Description == "سند إيراد" && r.AmountIn.Piastres == 3000);
        (await e.Treasury.GetBalanceAsync(e.Cash)).Piastres.ShouldBe(3000);

        var daily = await e.Reports.GetDailyTreasurySummaryAsync(new DateOnly(2026, 11, 27));
        var row = daily.Single(r => r.MethodId == e.Cash);
        row.IncomeIn.Piastres.ShouldBe(3000);
        row.Net.Piastres.ShouldBe(3000);

        await e.Incomes.VoidAsync(voucherId, "غلط");
        (await e.Treasury.GetBalanceAsync(e.Cash)).Piastres.ShouldBe(0);
        (await e.Treasury.GetJournalAsync(e.Cash)).ShouldNotContain(r => r.Description == "سند إيراد");
    }

    [Fact]
    public async Task Refused_income_voucher_consumes_no_number_PO_04()
    {
        var e = await CreateAsync();
        await Should.ThrowAsync<DomainException>(() => e.Incomes.RecordAsync(
            new DateOnly(2026, 11, 27), Guid.NewGuid(), 30m, e.Cash));

        var okId = await e.Incomes.RecordAsync(new DateOnly(2026, 11, 27), e.Category, 10m, e.Cash);
        var voucher = (await e.Incomes.ListAsync()).Single(v => v.Id == okId);
        voucher.Number.ShouldBe("1");
    }

    // ---------- DSH-01: dashboard ----------

    [Fact]
    public async Task Dashboard_tiles_match_their_source_reports_DSH_01_DSH_02()
    {
        var e = await CreateAsync();
        var today = e.Clock.Today;
        await BuyAsync(e, today, e.Supplier, 5m, 5m);                     // 5 in stock
        await e.Catalog.SetProductMinStockAsync(e.Product, 10m);          // low stock
        await SellAsync(e, today, 12m);                                   // today sales 12, open debtor
        await e.Payments.CreateAsync(today, e.Customer, PaymentDirection.Receipt, 50m, e.Cash, []);
        await e.Payments.CreateAsync(today, e.Customer, PaymentDirection.Receipt, 20m, e.Bank, []);
        await e.Incomes.RecordAsync(today, e.Category, 30m, e.Cash);      // cash drawer +30
        await e.Cheques.RecordAsync(ChequeDirection.Incoming, e.Customer, "101", "بنك",
            today.AddDays(3), 100m);
        await e.Cheques.RecordAsync(ChequeDirection.Incoming, e.Customer, "102", "بنك",
            today.AddDays(-1), 40m);
        await e.Cheques.RecordAsync(ChequeDirection.Outgoing, e.Supplier, "103", "بنك",
            today.AddDays(5), 70m);

        var tiles = await e.Dashboard.GetAsync();

        tiles.TodaySales.Piastres.ShouldBe(1200);
        tiles.TodayReceipts.Piastres.ShouldBe(7000);
        tiles.CashInDrawer.Piastres.ShouldBe(8000); // 50 cash receipt + 30 income; the 20 bank receipt is not drawer cash
        tiles.IncomingChequesDueThisWeek.Piastres.ShouldBe(10000);
        tiles.IncomingChequesOverdue.Piastres.ShouldBe(4000);
        tiles.OutgoingChequesDueThisWeek.Piastres.ShouldBe(7000);
        tiles.OutgoingChequesOverdue.Piastres.ShouldBe(0);
        tiles.LowStockCount.ShouldBe(1);
        // Stage 6 (D3): the 70.00 of receipts now settle the 12.00 of invoices (auto-allocation), so this
        // customer is in credit, not owing 12.00. A party in credit is not a debtor, so the tile is empty;
        // the positive-debtor case is covered by ShopWeekScenarioTests.
        tiles.TopDebtors.Count.ShouldBe(0);

        // DSH-02: the tile equals what the source report shows.
        var aging = await e.Reports.GetDebtAgingAsync(today);
        var customerOwed = aging.Rows.Where(r => r.IsCustomer && r.Outstanding > Money.Zero)
            .Aggregate(Money.Zero, (sum, r) => sum + r.Outstanding);
        customerOwed.Piastres.ShouldBe(0);
        tiles.TopDebtors.Sum(d => d.Outstanding.Piastres).ShouldBe(customerOwed.Piastres);
        tiles.LowStockCount.ShouldBe((await e.Reports.GetLowStockAsync()).Count);
    }
}
