using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Returns;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// Independent-review claims 1-3 (cash becomes a receipt; voiding one invoice keeps a shared receipt; return screen total).
public class ReceiptAndReturnPreviewFixTests
{
    private static PartyLedgerService Ledger(SalesPostingTests.Env e) =>
        new(new CatalogRepository(e.Ctx), new SalesInvoiceRepository(e.Ctx), new PurchaseInvoiceRepository(e.Ctx), new PartyPaymentRepository(e.Ctx),
            new SalesReturnRepository(e.Ctx));

    private sealed record State(long Paid, int Vouchers, long VoucherSum, long Treasury, long Balance, long AllocSum);

    private static async Task<State> Read(SalesPostingTests.Env e, Guid inv, Guid party, Guid method)
    {
        e.Ctx.ChangeTracker.Clear();
        var i = await new SalesInvoiceRepository(e.Ctx).GetWithLinesAsync(inv);
        var pr = new PartyPaymentRepository(e.Ctx);
        var pays = await pr.ListPostedAsync(null);
        long alloc = 0;
        foreach (var p in pays) alloc += (await pr.GetWithAllocationsAsync(p.Id))!.Allocations.Where(a => a.InvoiceId == inv).Sum(a => a.Amount.Piastres);
        var tre = new TreasuryJournalService(pr, new ExpenseRepository(e.Ctx));
        return new State(i!.PaidAmount.Piastres, pays.Count, pays.Sum(p => p.Amount.Piastres), (await tre.GetBalanceAsync(method)).Piastres,
            (await Ledger(e).GetBalanceAsync(party)).Piastres, alloc);
    }

    // the exact call SalesInvoiceViewModel.SaveAndPostAsync makes, plus the payment method the screen now supplies
    [Theory]
    [InlineData(750, 75000, 0)]       // received == total
    [InlineData(1000, 75000, 0)]      // received > total: voucher is min(received,total); change is not a voucher
    [InlineData(300, 30000, 45000)]   // partial + credit remainder
    public async Task Registered_customer_cash_becomes_one_allocated_receipt(int received, long voucher, long balance)
    {
        await using var e = await SalesPostingTests.Env.CreateAsync();
        var cash = await e.Catalog.CreatePaymentMethodAsync("نقدي", isCash: true);
        var id = await e.Draft(1m, 750m);
        await e.Sales.PostAsync(id, new PostSalesOptions(ReceivedAmount: received, AllowCreditRemainder: true, PaymentMethodId: cash));
        var s = await Read(e, id, e.Customer, cash);
        s.ShouldBe(new State(voucher, 1, voucher, voucher, balance, voucher));
    }

    [Fact]
    public async Task Walk_in_cash_customer_gets_a_receipt_and_zero_balance()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync();
        var cash = await e.Catalog.CreatePaymentMethodAsync("نقدي", isCash: true);
        var walk = await e.Catalog.GetOrCreateCashCustomerAsync();
        var id = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(new DateOnly(2026, 11, 27), walk, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 1m, 750m)]));
        await e.Sales.PostAsync(id, new PostSalesOptions(ReceivedAmount: 750m, PaymentMethodId: cash));
        (await Read(e, id, walk, cash)).ShouldBe(new State(75000, 1, 75000, 75000, 0, 75000));
    }

    [Fact]
    public async Task Walk_in_shortfall_is_still_refused_and_nothing_is_posted()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync();
        var cash = await e.Catalog.CreatePaymentMethodAsync("نقدي", isCash: true);
        var walk = await e.Catalog.GetOrCreateCashCustomerAsync();
        var id = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(new DateOnly(2026, 11, 27), walk, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 1m, 750m)]));
        await Should.ThrowAsync<DomainException>(() => e.Sales.PostAsync(id, new PostSalesOptions(ReceivedAmount: 300m, AllowCreditRemainder: true, PaymentMethodId: cash)));
        (await new PartyPaymentRepository(e.Ctx).ListPostedAsync(null)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Payment_method_list_puts_cash_methods_first_whatever_the_names()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync();
        await e.Catalog.CreatePaymentMethodAsync("أ تحويل بنكي", isCash: false);   // sorts before any cash name alphabetically
        await e.Catalog.CreatePaymentMethodAsync("ب فودافون كاش", isCash: false);
        await e.Catalog.CreatePaymentMethodAsync("ي نقدي خزنة", isCash: true);
        var list = await new CatalogRepository(e.Ctx).ListPaymentMethodsAsync();
        list.Count.ShouldBe(3);
        list[0].IsCash.ShouldBeTrue();
        list.Select(m => m.IsCash).ToArray().ShouldBe([true, false, false]);
        list.Skip(1).Select(m => m.Name).ToArray().ShouldBe(["أ تحويل بنكي", "ب فودافون كاش"]);   // by name inside each group
    }

    [Theory]
    [InlineData(750, false)]
    [InlineData(300, true)]
    public async Task Received_without_a_payment_method_is_refused_and_consumes_no_number(int received, bool credit)
    {
        await using var e = await SalesPostingTests.Env.CreateAsync();
        var id = await e.Draft(1m, 750m);
        var ex = await Should.ThrowAsync<DomainException>(() => e.Sales.PostAsync(id, new PostSalesOptions(ReceivedAmount: received, AllowCreditRemainder: credit)));
        ex.Message.ShouldContain("وسيلة الدفع");
        (await new PartyPaymentRepository(e.Ctx).ListPostedAsync(null)).ShouldBeEmpty();
        e.Ctx.ChangeTracker.Clear();
        (await new SalesInvoiceRepository(e.Ctx).GetWithLinesAsync(id))!.Number.ShouldBeNull();
        // an unpaid post (received 0 / not given) needs no method
        (await e.Sales.PostAsync(id, new PostSalesOptions())).Number.ShouldBe("1");
    }

    [Theory]
    [InlineData(100, 10000, 0)]     // QA case: invoice 100, received 100, no method
    [InlineData(60, 6000, 4000)]    // received 60 of 100 + credit: paid, balance and aging now agree (40)
    public async Task Received_without_a_method_uses_the_only_cash_method_and_records_the_voucher(int received, long voucher, long balance)
    {
        await using var e = await SalesPostingTests.Env.CreateAsync();
        var cash = await e.Catalog.CreatePaymentMethodAsync("نقدي", isCash: true);
        await e.Catalog.CreatePaymentMethodAsync("تحويل", isCash: false);          // non-cash methods do not make it ambiguous
        var id = await e.Draft(1m, 100m);
        await e.Sales.PostAsync(id, new PostSalesOptions(ReceivedAmount: received, AllowCreditRemainder: true));
        (await Read(e, id, e.Customer, cash)).ShouldBe(new State(voucher, 1, voucher, voucher, balance, voucher));
    }

    [Fact]
    public async Task Received_without_a_method_and_two_cash_methods_is_refused()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync();
        await e.Catalog.CreatePaymentMethodAsync("نقدي", isCash: true);
        await e.Catalog.CreatePaymentMethodAsync("خزنة 2", isCash: true);
        var id = await e.Draft(1m, 100m);
        await Should.ThrowAsync<DomainException>(() => e.Sales.PostAsync(id, new PostSalesOptions(ReceivedAmount: 100m)));
        (await new PartyPaymentRepository(e.Ctx).ListPostedAsync(null)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Cash_refund_is_allowed_after_a_cash_sale_and_void_with_payments_reverses_the_receipt()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync();
        var cash = await e.Catalog.CreatePaymentMethodAsync("نقدي", isCash: true);
        var id = await e.Draft(1m, 750m);
        await e.Sales.PostAsync(id, new PostSalesOptions(ReceivedAmount: 750m, AllowCreditRemainder: true, PaymentMethodId: cash));
        e.Ctx.ChangeTracker.Clear();
        var line = (await new SalesInvoiceRepository(e.Ctx).GetWithLinesAsync(id))!.Lines.Single();
        var svc = SalesReturnTests.Service(e);
        var rid = await svc.CreateDraftAsync(new CreateSalesReturnInput(new DateOnly(2026, 11, 27), e.Customer, e.Warehouse, id, null,
            [new SalesReturnLineInput(line.Id, e.Product, e.ProductUnit, 1m, null)]));
        await svc.PostAsync(rid, new PostReturnOptions(RefundMethod.CashRefund, "رجوع", cash));   // was refused with "customer owes" before the fix
        e.Ctx.ChangeTracker.Clear();
        var tre = new TreasuryJournalService(new PartyPaymentRepository(e.Ctx), new ExpenseRepository(e.Ctx));
        (await tre.GetBalanceAsync(cash)).Piastres.ShouldBe(0);                    // +750 receipt, -750 refund
        (await Ledger(e).GetBalanceAsync(e.Customer)).Piastres.ShouldBe(0);

        await using var e2 = await SalesPostingTests.Env.CreateAsync();
        var cash2 = await e2.Catalog.CreatePaymentMethodAsync("نقدي", isCash: true);
        var id2 = await e2.Draft(1m, 750m);
        await e2.Sales.PostAsync(id2, new PostSalesOptions(ReceivedAmount: 750m, AllowCreditRemainder: true, PaymentMethodId: cash2));
        await e2.Sales.VoidInvoiceWithPaymentsAsync(id2, "خطأ");
        var s = await Read(e2, id2, e2.Customer, cash2);
        s.Treasury.ShouldBe(0); s.Balance.ShouldBe(0); s.Paid.ShouldBe(0);
    }

    [Fact]
    public async Task Voiding_one_invoice_keeps_the_shared_receipt_for_the_other_invoice_and_the_remainder()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync();
        var cash = await e.Catalog.CreatePaymentMethodAsync("نقدي", isCash: true);
        var a = await e.Draft(1m, 100m); var b = await e.Draft(1m, 200m);
        await e.Sales.PostAsync(a, new PostSalesOptions()); await e.Sales.PostAsync(b, new PostSalesOptions());
        var pays = new PaymentService(new PartyPaymentRepository(e.Ctx), new SalesInvoiceRepository(e.Ctx), new PurchaseInvoiceRepository(e.Ctx),
            new DocumentSequenceRepository(e.Ctx), new UnitOfWork(e.Ctx), new FixedClock(new DateTime(2026, 11, 27, 10, 0, 0, DateTimeKind.Utc)));
        var pid = await pays.CreateAsync(new DateOnly(2026, 11, 27), e.Customer, PaymentDirection.Receipt, 500m, cash,
            [new AllocationInput(DocumentKind.SalesInvoice, a, 100m), new AllocationInput(DocumentKind.SalesInvoice, b, 200m)]);
        await e.Sales.VoidInvoiceWithPaymentsAsync(a, "خطأ");
        var s = await Read(e, b, e.Customer, cash);
        s.Paid.ShouldBe(20000);                 // B still paid (was 0 before the fix)
        s.Treasury.ShouldBe(50000);             // the 500 cash really was taken (was 0)
        s.Balance.ShouldBe(-30000);             // customer holds 300 credit: 500 paid - 200 owed (was +20000 debt)
        e.Ctx.ChangeTracker.Clear();
        var p = await new PartyPaymentRepository(e.Ctx).GetWithAllocationsAsync(pid);
        p!.Status.ShouldBe(DocumentStatus.Posted);
        p.Allocations.Single().InvoiceId.ShouldBe(b);
        (await pays.GetUnallocatedCreditAsync(e.Customer, PaymentDirection.Receipt)).Piastres.ShouldBe(30000);
        (await new SalesInvoiceRepository(e.Ctx).GetWithLinesAsync(a))!.PaidAmount.Piastres.ShouldBe(0);
    }

    [Fact]
    public async Task A_receipt_that_paid_only_the_voided_invoice_is_voided_with_it()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync();
        var cash = await e.Catalog.CreatePaymentMethodAsync("نقدي", isCash: true);
        var a = await e.Draft(1m, 100m); var b = await e.Draft(1m, 200m);
        await e.Sales.PostAsync(a, new PostSalesOptions()); await e.Sales.PostAsync(b, new PostSalesOptions());
        var pays = new PaymentService(new PartyPaymentRepository(e.Ctx), new SalesInvoiceRepository(e.Ctx), new PurchaseInvoiceRepository(e.Ctx),
            new DocumentSequenceRepository(e.Ctx), new UnitOfWork(e.Ctx), new FixedClock(new DateTime(2026, 11, 27, 10, 0, 0, DateTimeKind.Utc)));
        var pa = await pays.CreateAsync(new DateOnly(2026, 11, 27), e.Customer, PaymentDirection.Receipt, 100m, cash, [new AllocationInput(DocumentKind.SalesInvoice, a, 100m)]);
        await pays.CreateAsync(new DateOnly(2026, 11, 27), e.Customer, PaymentDirection.Receipt, 200m, cash, [new AllocationInput(DocumentKind.SalesInvoice, b, 200m)]);
        await e.Sales.VoidInvoiceWithPaymentsAsync(a, "خطأ");
        var s = await Read(e, b, e.Customer, cash);
        s.Paid.ShouldBe(20000); s.Treasury.ShouldBe(20000); s.Balance.ShouldBe(0); s.Vouchers.ShouldBe(1);
        e.Ctx.ChangeTracker.Clear();
        (await new PartyPaymentRepository(e.Ctx).GetWithAllocationsAsync(pa))!.Status.ShouldBe(DocumentStatus.Voided);
    }

    // ---- claim 3 ----
    [Fact]
    public async Task Return_preview_shows_the_header_discount_share_the_posting_uses()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync();
        var id = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(new DateOnly(2026, 11, 27), e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 2m, 500m)], DiscountKind.Amount, 100m));
        await e.Sales.PostAsync(id, new PostSalesOptions());
        e.Ctx.ChangeTracker.Clear();
        var line = (await new SalesInvoiceRepository(e.Ctx).GetWithLinesAsync(id))!.Lines.Single();
        var svc = SalesReturnTests.Service(e);
        CreateSalesReturnInput In(decimal q) => new(new DateOnly(2026, 11, 27), e.Customer, e.Warehouse, id, null, [new SalesReturnLineInput(line.Id, e.Product, e.ProductUnit, q, null)]);
        var pv = await svc.PreviewTotalAsync(In(1m));
        pv.Total.Piastres.ShouldBe(45000);            // screen used to show 50000
        pv.HeaderDiscountShare.Piastres.ShouldBe(5000);
        (await svc.PreviewTotalAsync(In(2m))).Total.Piastres.ShouldBe(90000);
        (await new SalesReturnRepository(e.Ctx).ListPostedAsync(e.Customer)).ShouldBeEmpty();   // preview persists nothing
    }

    [Theory]
    [InlineData(DiscountKind.Amount, 100)]
    [InlineData(DiscountKind.Percentage, 10)]
    [InlineData(DiscountKind.Amount, 33)]
    public async Task Preview_equals_posted_total_for_multi_line_and_cumulative_partial_returns(DiscountKind kind, int value)
    {
        await using var e = await SalesPostingTests.Env.CreateAsync();
        var unit2 = await e.Catalog.CreateUnitAsync("علبة");
        var p2 = await e.Catalog.CreateProductAsync("P2", "صنف 2", unit2);
        await TestStock.SeedAsync(e.Ctx, p2);
        var pu2 = (await new CatalogRepository(e.Ctx).GetProductWithUnitsAsync(p2))!.Units.First().Id;
        var id = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(new DateOnly(2026, 11, 27), e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 3m, 33.33m), new InvoiceLineInput(p2, pu2, 7m, 12.5m)], kind, value));
        await e.Sales.PostAsync(id, new PostSalesOptions());
        e.Ctx.ChangeTracker.Clear();
        var lines = (await new SalesInvoiceRepository(e.Ctx).GetWithLinesAsync(id))!.Lines.OrderBy(l => l.LineNo).ToList();
        var svc = SalesReturnService_(e);
        long sumPosted = 0;
        foreach (var (q1, q2) in new[] { (1m, 2m), (1m, 3m), (1m, 2m) })
        {
            var input = new CreateSalesReturnInput(new DateOnly(2026, 11, 27), e.Customer, e.Warehouse, id, null,
                [new SalesReturnLineInput(lines[0].Id, e.Product, e.ProductUnit, q1, null), new SalesReturnLineInput(lines[1].Id, p2, pu2, q2, null)]);
            var pv = await svc.PreviewTotalAsync(input);
            var rid = await svc.CreateDraftAsync(input);
            await svc.PostAsync(rid, new PostReturnOptions(RefundMethod.CreditBalance, "رجوع"));
            e.Ctx.ChangeTracker.Clear();
            var posted = (await new SalesReturnRepository(e.Ctx).ListPostedAsync(e.Customer)).OrderBy(r => r.PostedAt).Last();
            pv.Total.ShouldBe(posted.Total);
            sumPosted += posted.Total.Piastres;
        }
        var inv = await new SalesInvoiceRepository(e.Ctx).GetWithLinesAsync(id);
        sumPosted.ShouldBe(inv!.Total.Piastres);   // full return in three steps credits exactly the invoice net
    }

    private static SalesReturnService SalesReturnService_(SalesPostingTests.Env e) => SalesReturnTests.Service(e);
}
