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

/// <summary>PAY-04 installments, BAT-02 FEFO + per-batch guard, BAT-03 expiry report, RPT-09 closing accounts.</summary>
public class BeyondBuild1Part4Tests
{
    private sealed record Env(
        AlabedDbContext Ctx, CatalogService Catalog, SalesInvoiceService Sales,
        PurchaseInvoiceService Purchase, PaymentService Payments, ReportsService Reports,
        InstallmentService Installments, InventoryService Inventory, ExpenseService Expenses,
        IncomeVoucherService Incomes,
        Guid Warehouse, Guid Unit, Guid Customer, Guid Supplier,
        Guid Product, Guid ProductUnit, Guid Cash, Guid Category, FixedClock Clock);

    private static async Task<Env> CreateAsync(bool trackInventory = true)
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
        var expRepo = new ExpenseRepository(c); var catRepo = new ExpenseCategoryRepository(c);
        var incRepo = new IncomeVoucherRepository(c);
        var catalog = new CatalogService(cat, uow);
        var settings = new SettingsService(set, uow);
        await settings.SetTrackInventoryAsync(trackInventory);
        var salesSvc = new SalesInvoiceService(sales, pur, cat, stock, seq, pays, set, uow, clock);
        var purSvc = new PurchaseInvoiceService(pur, cat, stock, seq, set, uow, clock);
        var paySvc = new PaymentService(pays, sales, pur, seq, uow, clock);
        var reports = new ReportsService(cat, sales, pur, pays, expRepo, new ChequeRepository(c), stock,
            new PartyLedgerService(cat, sales, pur, pays), incRepo, null,
            new InstallmentRepository(c), new SalesReturnRepository(c));
        var installments = new InstallmentService(new InstallmentRepository(c), sales, uow);
        var inventory = new InventoryService(stock, set);
        var expenses = new ExpenseService(expRepo, catRepo, cat, seq, uow, clock);
        var incomes = new IncomeVoucherService(incRepo, catRepo, cat, seq, uow, clock);

        var wh = await catalog.CreateWarehouseAsync("الرئيسي");
        var unit = await catalog.CreateUnitAsync("قطعة");
        var customer = await catalog.CreatePartyAsync("C1", "عميل", PartyType.Customer);
        var supplier = await catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        var prod = await catalog.CreateProductAsync("P1", "دواء", unit);
        var pu = (await cat.GetProductWithUnitsAsync(prod))!.Units.First().Id;
        var cash = await catalog.CreatePaymentMethodAsync("نقدي", isCash: true);
        var category = await expenses.AddCategoryAsync("إيجار");

        return new Env(c, catalog, salesSvc, purSvc, paySvc, reports, installments, inventory,
            expenses, incomes, wh, unit, customer, supplier, prod, pu, cash, category, clock);
    }

    private static async Task<Guid> SellAsync(Env e, decimal qty, decimal price, Guid? batchId = null)
    {
        var id = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            e.Clock.Today, e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, qty, price, BatchId: batchId)]));
        await e.Sales.PostAsync(id, new PostSalesOptions());
        return id;
    }

    private static async Task BuyBatchAsync(Env e, decimal qty, decimal cost, string batchNo, DateOnly expiry)
    {
        var id = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            new DateOnly(2026, 11, 1), e.Supplier, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, qty, cost, BatchNo: batchNo, ExpiryDate: expiry)]));
        await e.Purchase.PostAsync(id);
    }

    // ---------- PAY-04: installments ----------

    [Fact]
    public async Task Due_installments_report_flags_the_overdue_unpaid_one_T_PAY_04a()
    {
        var e = await CreateAsync();
        await BuyBatchAsync(e, 10m, 5m, "B0", new DateOnly(2028, 1, 1));
        var invoiceId = await SellAsync(e, 1m, 400m);

        // 4 monthly installments of 100 each.
        await e.Installments.SetScheduleAsync(invoiceId,
        [
            new InstallmentInput(new DateOnly(2026, 10, 1), 100m), // overdue by report time
            new InstallmentInput(new DateOnly(2026, 11, 1), 100m),
            new InstallmentInput(new DateOnly(2026, 12, 1), 100m),
            new InstallmentInput(new DateOnly(2027, 1, 1), 100m),
        ]);

        // Pay 150: covers installment 1 fully and half of 2.
        await e.Payments.CreateAsync(e.Clock.Today, e.Customer, PaymentDirection.Receipt, 150m, e.Cash,
            [new AllocationInput(DocumentKind.SalesInvoice, invoiceId, 150m)]);

        var rows = await e.Reports.GetDueInstallmentsAsync(e.Clock.Today);
        rows.Count.ShouldBe(3); // installment 1 settled
        rows[0].InstallmentNo.ShouldBe(2);
        rows[0].Outstanding.Piastres.ShouldBe(5000);
        rows[0].DaysOverdue.ShouldBe(26); // due 11-01, today 11-27
        rows[0].CustomerName.ShouldBe("عميل");
        rows[1].DaysOverdue.ShouldBe(0);
        rows[2].DaysOverdue.ShouldBe(0);

        var schedule = await e.Installments.GetScheduleAsync(invoiceId);
        schedule.Count.ShouldBe(4);
    }

    [Fact]
    public async Task Installment_schedule_must_equal_the_invoice_total()
    {
        var e = await CreateAsync();
        await BuyBatchAsync(e, 5m, 5m, "B0", new DateOnly(2028, 1, 1));
        var invoiceId = await SellAsync(e, 1m, 400m);
        var ex = await Should.ThrowAsync<DomainException>(() => e.Installments.SetScheduleAsync(invoiceId,
            [new InstallmentInput(new DateOnly(2026, 12, 1), 100m)]));
        // The rule is unchanged (a wrong-sum schedule is refused); the wording now names what the schedule must
        // sum to, which is what is still owed, not the invoice total (stage 6, WPF diff).
        ex.Message.ShouldContain("يساوي المتبقي على الفاتورة");
    }

    // ---------- BAT-02: FEFO + per-batch guard ----------

    [Fact]
    public async Task Fefo_suggestion_allocates_earliest_expiry_first_T_BAT_02a()
    {
        var e = await CreateAsync();
        await BuyBatchAsync(e, 5m, 5m, "A", e.Clock.Today.AddDays(30));
        await BuyBatchAsync(e, 10m, 5m, "B", e.Clock.Today.AddDays(90));

        var suggestion = await e.Inventory.SuggestFefoAsync(e.Product, e.Warehouse, 7m);

        suggestion.Count.ShouldBe(2);
        suggestion[0].BatchNo.ShouldBe("A");
        suggestion[0].Suggested.Thousandths.ShouldBe(5000);
        suggestion[1].BatchNo.ShouldBe("B");
        suggestion[1].Suggested.Thousandths.ShouldBe(2000);
    }

    [Fact]
    public async Task Selling_more_than_a_batch_holds_is_refused_T_BAT_02b()
    {
        var e = await CreateAsync();
        await BuyBatchAsync(e, 5m, 5m, "A", e.Clock.Today.AddDays(30));
        await BuyBatchAsync(e, 10m, 5m, "B", e.Clock.Today.AddDays(90));
        var stock = new StockRepository(e.Ctx);
        var batchA = (await stock.ListBatchesAsync(e.Product)).Single(b => b.BatchNo == "A");

        // 6 from batch A (holds 5) although the product total (15) covers it.
        var id = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            e.Clock.Today, e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 6m, 8m, BatchId: batchA.Id)]));
        var ex = await Should.ThrowAsync<DomainException>(() => e.Sales.PostAsync(id, new PostSalesOptions()));
        ex.Message.ShouldContain("التشغيلة");

        // 5 from A is fine.
        await SellAsync(e, 5m, 8m, batchA.Id);
        var after = await e.Inventory.SuggestFefoAsync(e.Product, e.Warehouse, 1m);
        after.Single().BatchNo.ShouldBe("B"); // A is empty
    }

    // ---------- BAT-03/RPT-11: expiry report ----------

    [Fact]
    public async Task Expiry_report_shows_batches_inside_the_window_and_the_expired_T_BAT_03a()
    {
        var e = await CreateAsync();
        await BuyBatchAsync(e, 5m, 5m, "SOON", e.Clock.Today.AddDays(10));
        await BuyBatchAsync(e, 5m, 5m, "LATE", e.Clock.Today.AddDays(120));
        await BuyBatchAsync(e, 5m, 5m, "GONE", e.Clock.Today.AddDays(-3));

        var in90 = await e.Reports.GetExpiringBatchesAsync(e.Clock.Today, withinDays: 90);
        in90.Select(r => r.BatchNo).ShouldBe(["GONE", "SOON"]);
        in90.Single(r => r.BatchNo == "GONE").IsExpired.ShouldBeTrue();
        in90.Single(r => r.BatchNo == "SOON").DaysLeft.ShouldBe(10);

        var in5 = await e.Reports.GetExpiringBatchesAsync(e.Clock.Today, withinDays: 5);
        in5.Select(r => r.BatchNo).ShouldBe(["GONE"]);
    }

    // ---------- RPT-09: income statement + balance sheet ----------

    [Fact]
    public async Task Income_statement_and_balance_sheet_add_up_RPT_09()
    {
        var e = await CreateAsync();
        var today = e.Clock.Today;
        await BuyBatchAsync(e, 10m, 5m, "B0", new DateOnly(2028, 1, 1));  // pay later: supplier payable 50
        await SellAsync(e, 4m, 8m);                                        // revenue 32, COGS 20, on credit: receivable 32
        await e.Expenses.RecordAsync(today, e.Category, 3m, e.Cash);       // expense 3 out of cash (cash goes negative -3)
        await e.Incomes.RecordAsync(today, e.Category, 2m, e.Cash);        // other income 2 into cash

        var income = await e.Reports.GetIncomeStatementAsync(today, today);
        income.Revenue.Piastres.ShouldBe(3200);
        income.CostOfGoodsSold.Piastres.ShouldBe(2000);
        income.GrossProfit.Piastres.ShouldBe(1200);
        income.Expenses.Piastres.ShouldBe(300);
        income.OtherIncome.Piastres.ShouldBe(200);
        income.NetProfit.Piastres.ShouldBe(1100);

        var sheet = await e.Reports.GetBalanceSheetAsync(today);
        sheet.Inventory.Piastres.ShouldBe(3000);        // 6 left @ 5
        sheet.CustomerReceivables.Piastres.ShouldBe(3200);
        sheet.SupplierPayables.Piastres.ShouldBe(5000);
        sheet.CashAndBanks.Piastres.ShouldBe(-100);     // -3 expense + 2 income
        sheet.TotalAssets.ShouldBe(sheet.CashAndBanks + sheet.Inventory + sheet.CustomerReceivables + sheet.ChequesUnderCollection);
        sheet.Equity.ShouldBe(sheet.TotalAssets - sheet.TotalLiabilities);
    }
}
