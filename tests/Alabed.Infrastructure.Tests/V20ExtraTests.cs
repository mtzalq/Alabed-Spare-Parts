using Microsoft.Extensions.DependencyInjection;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// Gap tests for v1.20 backend: income vouchers, stock count, debt aging, credit offset, dashboard. Real SQLite file via AppHost.
public class V20ExtraTests : IAsyncLifetime
{
    string file = null!; Microsoft.Extensions.Hosting.IHost host = null!; DateOnly today;
    Guid wh, cash, cust, cust2, supp, prod, pu, cat;

    public async Task InitializeAsync()
    {
        file = Path.Combine(Path.GetTempPath(), $"alabed-v20-{Guid.NewGuid():N}.db");
        host = AppHost.Build(file, extra: s => s.AddSingleton<ISystemClock>(new FixedClock(new DateTime(2026, 11, 27, 22, 30, 0, DateTimeKind.Utc))), training: false);   // PO-67: fixed 22:30 UTC = 00:30 Cairo next day, so the business day differs from the UTC day deterministically
        await AppHost.InitializeDatabaseAsync(host.Services);
        today = await new BusinessDateService(host.Services.GetRequiredService<ISystemClock>()).TodayAsync();   // PO-67: documents are dated by the business day (Cairo), not the UTC date; frozen boundary evidence lives in BusinessDateTests
        using var s = host.Services.CreateScope(); var c = s.ServiceProvider.GetRequiredService<CatalogService>();
        var unit = await c.CreateUnitAsync("قطعة"); wh = await c.CreateWarehouseAsync("الرئيسي");
        // v27 adaptation: the starter seeder already creates نقدي on every real database, and
        // CreatePaymentMethodAsync now refuses duplicate names, so reuse the starter method.
        cash = (await s.ServiceProvider.GetRequiredService<ICatalogRepository>().ListPaymentMethodsAsync())
            .Single(m => m.Name == "نقدي").Id;
        cust = await c.CreatePartyAsync("C1", "عميل أ", PartyType.Customer); cust2 = await c.CreatePartyAsync("C2", "عميل ب", PartyType.Customer);
        supp = await c.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        prod = await c.CreateProductAsync("P1", "بلية", unit);
        pu = (await s.ServiceProvider.GetRequiredService<ICatalogRepository>().GetProductWithUnitsAsync(prod))!.Units.First().Id;
        cat = await s.ServiceProvider.GetRequiredService<ExpenseService>().AddCategoryAsync("متنوع");
        // Adaptation (noted in the v23 report): these tests exercise stock movements, counts and
        // valuation, which only exist with inventory tracking on (INV-01: default is off), so the
        // fixture turns it on the way the one-click wizard would.
        await s.ServiceProvider.GetRequiredService<SettingsService>().SetTrackInventoryAsync(true);
        await Buy(100m, 6m);
    }
    public Task DisposeAsync()
    { host.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); foreach (var x in new[] { file, file + "-wal", file + "-shm" }) if (File.Exists(x)) File.Delete(x); return Task.CompletedTask; }

    IEnumerable<DebtAgingRow> Mine(DebtAgingReport r) => r.Rows.Where(x => x.PartyId == cust || x.PartyId == cust2 || x.PartyId == supp);
    T Svc<T>(out IServiceScope s) where T : notnull { s = host.Services.CreateScope(); return s.ServiceProvider.GetRequiredService<T>(); }

    async Task Buy(decimal qty, decimal cost)
    {
        var p = Svc<PurchaseInvoiceService>(out var s); using var _ = s;
        await p.PostAsync(await p.CreateDraftAsync(new CreatePurchaseInvoiceInput(today, supp, null, wh, null, null, [new InvoiceLineInput(prod, pu, qty, cost)])));
    }
    async Task<Guid> Sell(Guid customer, decimal qty, decimal price, DateOnly? date = null, DateOnly? due = null)
    {
        var sv = Svc<SalesInvoiceService>(out var s); using var _ = s;
        var id = await sv.CreateDraftAsync(new CreateSalesInvoiceInput(date ?? today, customer, null, wh, due, null, [new InvoiceLineInput(prod, pu, qty, price)]));
        await sv.PostAsync(id, new PostSalesOptions()); return id;
    }
    async Task<Guid> Receive(Guid customer, decimal amt, params AllocationInput[] alloc)
    { var p = Svc<PaymentService>(out var s); using var _ = s; return await p.CreateAsync(today, customer, PaymentDirection.Receipt, amt, cash, alloc); }

    // ---- income vouchers ----
    [Fact] public async Task Income_voucher_raises_treasury_and_daily_summary_and_void_removes_it_and_consumes_no_second_number()
    {
        var inc = Svc<IncomeVoucherService>(out var s1); using var _1 = s1;
        var id = await inc.RecordAsync(today, cat, 200m, cash);
        var tr = Svc<TreasuryJournalService>(out var s2); using var _2 = s2;
        (await tr.GetBalanceAsync(cash)).Piastres.ShouldBe(20000);
        var rep = Svc<ReportsService>(out var s3); using var _3 = s3;
        var row = (await rep.GetDailyTreasurySummaryAsync(today)).Single(r => r.MethodId == cash);
        row.IncomeIn.Piastres.ShouldBe(20000); row.Net.Piastres.ShouldBe(20000);
        await inc.VoidAsync(id, "خطأ");
        (await tr.GetBalanceAsync(cash)).Piastres.ShouldBe(0);
        await Should.ThrowAsync<DomainException>(() => inc.VoidAsync(id, "تاني"));
        await Should.ThrowAsync<DomainException>(() => inc.VoidAsync(Guid.NewGuid(), "x"));
        await Should.ThrowAsync<Exception>(() => inc.RecordAsync(today, cat, 0m, cash));
        var next = await inc.RecordAsync(today, cat, 50m, cash);
        (await inc.ListAsync()).Single(v => v.Id == next).Number.ShouldBe("2");   // refused zero-amount consumed no number, voided #1 stays consumed
    }

    [Fact] public async Task Dashboard_cash_in_drawer_includes_income_and_excludes_voided_income()
    {
        var d0 = Svc<DashboardService>(out var s0); using var _0 = s0; var baseCash = (await d0.GetAsync()).CashInDrawer.Piastres;
        var inc = Svc<IncomeVoucherService>(out var s1); using var _1 = s1;
        await inc.RecordAsync(today, cat, 200m, cash);
        var v = await inc.RecordAsync(today, cat, 70m, cash); await inc.VoidAsync(v, "خطأ");
        var d = Svc<DashboardService>(out var s2); using var _2 = s2;
        (await d.GetAsync()).CashInDrawer.Piastres.ShouldBe(baseCash + 20000);
    }

    // ---- stock count ----
    [Fact] public async Task Stock_count_surplus_and_shortage_adjust_stock_and_appear_in_item_movements()
    {
        var sc = Svc<StockCountService>(out var s); using var _ = s;
        var rep = Svc<ReportsService>(out var s2); using var _2 = s2;
        var a = await sc.CreateSessionAsync(today, wh);
        await sc.SetCountAsync(a, prod, 95m); await sc.ApproveAsync(a);                 // shortage 5
        (await rep.GetItemMovementsAsync(prod)).Last().RunningOnHand.Thousandths.ShouldBe(95000);
        var b = await sc.CreateSessionAsync(today, wh);
        await sc.SetCountAsync(b, prod, 98m); await sc.ApproveAsync(b);                 // surplus 3
        (await rep.GetItemMovementsAsync(prod)).Last().RunningOnHand.Thousandths.ShouldBe(98000);
        (await rep.GetStockValuationAsync(wh)).Single(r => r.ProductId == prod).OnHand.Thousandths.ShouldBe(98000);
    }

    [Fact] public async Task Stock_count_equal_to_book_writes_no_movement_and_approving_twice_is_refused()
    {
        var sc = Svc<StockCountService>(out var s); using var _ = s;
        var rep = Svc<ReportsService>(out var s2); using var _2 = s2;
        var before = (await rep.GetItemMovementsAsync(prod)).Count;
        var a = await sc.CreateSessionAsync(today, wh); await sc.SetCountAsync(a, prod, 100m); await sc.ApproveAsync(a);
        (await rep.GetItemMovementsAsync(prod)).Count.ShouldBe(before);
        await Should.ThrowAsync<DomainException>(() => sc.ApproveAsync(a));
        await Should.ThrowAsync<DomainException>(() => sc.SetCountAsync(a, prod, 50m));   // locked after approval
        await Should.ThrowAsync<Exception>(() => sc.SetCountAsync(Guid.NewGuid(), prod, 1m));
    }

    [Fact] public async Task Stock_count_uncounted_items_are_untouched_unless_the_owner_chooses_to_zero_them()
    {
        var sc = Svc<StockCountService>(out var s); using var _ = s;
        var rep = Svc<ReportsService>(out var s2); using var _2 = s2;
        var a = await sc.CreateSessionAsync(today, wh); await Should.ThrowAsync<DomainException>(() => sc.ApproveAsync(a));       // nothing counted: premise change (review item B), an empty session is refused, not approved silently
        (await rep.GetStockValuationAsync(wh)).Single(r => r.ProductId == prod).OnHand.Thousandths.ShouldBe(100000);
        var b = await sc.CreateSessionAsync(today, wh); await sc.ApproveAsync(b, adjustUncounted: true);
        (await rep.GetStockValuationAsync(wh)).Single(r => r.ProductId == prod).OnHand.Thousandths.ShouldBe(0);
    }

    [Fact] public async Task Stock_count_negative_quantity_is_refused()
    {
        var sc = Svc<StockCountService>(out var s); using var _ = s;
        var a = await sc.CreateSessionAsync(today, wh);
        await Should.ThrowAsync<DomainException>(() => sc.SetCountAsync(a, prod, -1m));
    }

    // ---- debt aging ----
    [Theory]
    [InlineData(0, "0-30")] [InlineData(30, "0-30")] [InlineData(31, "31-60")] [InlineData(60, "31-60")] [InlineData(61, "61-90")] [InlineData(90, "61-90")] [InlineData(91, "+90")]
    public async Task Aging_bucket_boundaries(int daysAgo, string bucket)
    {
        await Sell(cust, 1m, 100m, today.AddDays(-daysAgo));
        var rep = Svc<ReportsService>(out var s); using var _ = s;
        var all = Mine(await rep.GetDebtAgingAsync(today));
        var r = all.Single(x => x.IsCustomer);
        r.Bucket.ShouldBe(bucket); r.DaysPast.ShouldBe(daysAgo); r.Outstanding.Piastres.ShouldBe(10000);
    }

    [Fact] public async Task Aging_uses_the_due_date_when_set_and_shows_which_basis()
    {
        await Sell(cust, 1m, 100m, today.AddDays(-100), today.AddDays(-10));
        var rep = Svc<ReportsService>(out var s); using var _ = s;
        var r = Mine(await rep.GetDebtAgingAsync(today)).Single(x => x.IsCustomer);
        r.DaysPast.ShouldBe(10); r.Bucket.ShouldBe("0-30"); r.AgeFromDueDate.ShouldBeTrue();
    }

    [Fact] public async Task Aging_shows_only_the_unpaid_part_and_a_voided_payment_reopens_the_invoice()
    {
        var inv = await Sell(cust, 1m, 1000m, today.AddDays(-40));
        var pay = await Receive(cust, 600m, new AllocationInput(DocumentKind.SalesInvoice, inv, 600m));
        var rep = Svc<ReportsService>(out var s); using var _ = s;
        Mine(await rep.GetDebtAgingAsync(today)).Single(x => x.IsCustomer).Outstanding.Piastres.ShouldBe(40000);
        var p = Svc<PaymentService>(out var s2); using var _2 = s2; await p.VoidAsync(pay, "خطأ");
        Mine(await rep.GetDebtAgingAsync(today)).Single(x => x.IsCustomer).Outstanding.Piastres.ShouldBe(100000);
        var full = await Receive(cust, 1000m, new AllocationInput(DocumentKind.SalesInvoice, inv, 1000m));
        Mine(await rep.GetDebtAgingAsync(today)).Where(x => x.IsCustomer).ShouldBeEmpty();
    }

    [Fact] public async Task Aging_splits_customers_from_suppliers_and_ignores_voided_invoices()
    {
        await Sell(cust, 1m, 100m, today.AddDays(-5));
        var gone = await Sell(cust2, 1m, 80m, today.AddDays(-5));
        var sv = Svc<SalesInvoiceService>(out var s0); using var _0 = s0; await sv.VoidAsync(gone, "خطأ");
        var rep = Svc<ReportsService>(out var s); using var _ = s;
        var r = Mine(await rep.GetDebtAgingAsync(today)).ToList();
        r.Count(x => x.IsCustomer).ShouldBe(1); r.Where(x => x.IsCustomer).Sum(x => x.Outstanding.Piastres).ShouldBe(10000);
        r.Where(x => !x.IsCustomer).Sum(x => x.Outstanding.Piastres).ShouldBe(60000);   // the 100 x 6 purchase is unpaid
    }
    // ---- credit offset ----
    [Fact] public async Task Offset_uses_only_unallocated_credit_oldest_first_and_moves_no_cash()
    {
        await Receive(cust, 500m);                                            // advance, unallocated
        var inv = await Sell(cust, 1m, 300m);
        var p = Svc<PaymentService>(out var s); using var _ = s;
        (await p.GetUnallocatedCreditAsync(cust, PaymentDirection.Receipt)).Piastres.ShouldBe(50000);
        (await p.ApplyCreditAsync(cust, DocumentKind.SalesInvoice, inv)).Piastres.ShouldBe(30000);
        (await p.GetUnallocatedCreditAsync(cust, PaymentDirection.Receipt)).Piastres.ShouldBe(20000);
        var tr = Svc<TreasuryJournalService>(out var s2); using var _2 = s2;
        (await tr.GetBalanceAsync(cash)).Piastres.ShouldBe(50000);            // unchanged by the offset
        (await p.ApplyCreditAsync(cust, DocumentKind.SalesInvoice, inv)).Piastres.ShouldBe(0);   // already covered: nothing more applied
    }

    [Fact] public async Task Offset_larger_invoice_takes_all_credit_and_refuses_another_customers_invoice()
    {
        await Receive(cust, 200m);
        var big = await Sell(cust, 1m, 800m); var other = await Sell(cust2, 1m, 100m);
        var p = Svc<PaymentService>(out var s); using var _ = s;
        (await p.ApplyCreditAsync(cust, DocumentKind.SalesInvoice, big)).Piastres.ShouldBe(20000);
        (await p.GetUnallocatedCreditAsync(cust, PaymentDirection.Receipt)).Piastres.ShouldBe(0);
        await Should.ThrowAsync<DomainException>(() => p.ApplyCreditAsync(cust, DocumentKind.SalesInvoice, other));
        var rep = Svc<ReportsService>(out var s2); using var _2 = s2;
        Mine(await rep.GetDebtAgingAsync(today)).Single(r => r.IsCustomer && r.InvoiceId == big).Outstanding.Piastres.ShouldBe(60000);
    }

    [Fact] public async Task Voiding_the_credit_source_receipt_reopens_the_offset_invoice()
    {
        var src = await Receive(cust, 300m); var inv = await Sell(cust, 1m, 300m);
        var p = Svc<PaymentService>(out var s); using var _ = s;
        await p.ApplyCreditAsync(cust, DocumentKind.SalesInvoice, inv);
        var rep = Svc<ReportsService>(out var s2); using var _2 = s2;
        Mine(await rep.GetDebtAgingAsync(today)).Where(x => x.IsCustomer).ShouldBeEmpty();
        await p.VoidAsync(src, "خطأ");
        Mine(await rep.GetDebtAgingAsync(today)).Single(x => x.IsCustomer).Outstanding.Piastres.ShouldBe(30000);
    }

    // ---- dashboard ----
    [Fact] public async Task Dashboard_tiles_match_their_sources()
    {
        var d0 = Svc<DashboardService>(out var sb); using var _b = sb; var b = await d0.GetAsync();
        await Sell(cust, 1m, 500m); await Sell(cust2, 1m, 90000m, today.AddDays(-45));
        await Receive(cust, 100m);
        var ch = Svc<ChequeService>(out var s0); using var _0 = s0;
        await ch.RecordAsync(ChequeDirection.Incoming, cust, "1", "ب", today.AddDays(3), 400m);
        await ch.RecordAsync(ChequeDirection.Incoming, cust, "2", "ب", today.AddDays(-2), 250m);
        await ch.RecordAsync(ChequeDirection.Outgoing, supp, "3", "ب", today.AddDays(30), 90m);
        var d = Svc<DashboardService>(out var s); using var _ = s;
        var t = await d.GetAsync();
        (t.TodaySales.Piastres - b.TodaySales.Piastres).ShouldBe(50000); (t.TodayReceipts.Piastres - b.TodayReceipts.Piastres).ShouldBe(10000);
        (t.IncomingChequesDueThisWeek.Piastres - b.IncomingChequesDueThisWeek.Piastres).ShouldBe(40000); (t.IncomingChequesOverdue.Piastres - b.IncomingChequesOverdue.Piastres).ShouldBe(25000);
        (t.OutgoingChequesDueThisWeek.Piastres - b.OutgoingChequesDueThisWeek.Piastres).ShouldBe(0);
        var mine = (await d.GetAsync(1000)).TopDebtors.Single(x => x.PartyId == cust2); mine.Outstanding.Piastres.ShouldBe(9000000); mine.OldestDaysPast.ShouldBe(45);
    }
}
