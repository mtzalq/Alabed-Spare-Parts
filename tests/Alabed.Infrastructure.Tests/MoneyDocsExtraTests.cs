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

/// Gap-filling tests for backend v12: cheque state guards, expense void guards, payment allocation guards.
public class MoneyDocsExtraTests
{
    sealed class Env : IAsyncDisposable
    {
        public AlabedDbContext Ctx = null!; public ChequeService Cheques = null!; public PaymentService Pay = null!;
        public TreasuryJournalService Treasury = null!; public PartyLedgerService Ledger = null!; public ExpenseService Expenses = null!;
        public Guid Cash, Customer, Customer2, Invoice, Category;
        public static async Task<Env> CreateAsync(decimal saleTotal = 1500m)
        {
            var conn = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:"); await conn.OpenAsync();
            var c = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(conn).Options);
            await c.Database.EnsureCreatedAsync();
            var clock = new FixedClock(new DateTime(2026, 11, 27, 10, 0, 0, DateTimeKind.Utc));
            ICatalogRepository cat = new CatalogRepository(c); ISettingsRepository set = new SettingsRepository(c);
            IUnitOfWork uow = new UnitOfWork(c); var seq = new DocumentSequenceRepository(c);
            var sales = new SalesInvoiceRepository(c); var pur = new PurchaseInvoiceRepository(c);
            var pays = new PartyPaymentRepository(c); IAuditLogRepository audit = new AuditLogRepository(c);
            var expRepo = new ExpenseRepository(c);
            var catalog = new CatalogService(cat, uow);
            var e = new Env { Ctx = c };
            e.Pay = new PaymentService(pays, sales, pur, seq, uow, clock, audit);
            e.Cheques = new ChequeService(new ChequeRepository(c), cat, e.Pay, uow, clock, audit);
            e.Ledger = new PartyLedgerService(cat, sales, pur, pays);
            e.Treasury = new TreasuryJournalService(pays, expRepo);
            e.Expenses = new ExpenseService(expRepo, new ExpenseCategoryRepository(c), cat, seq, uow, clock, audit);
            e.Cash = await catalog.CreatePaymentMethodAsync("نقدي");
            e.Category = await e.Expenses.AddCategoryAsync("كهرباء");
            var unit = await catalog.CreateUnitAsync("قطعة");
            e.Customer = await catalog.CreatePartyAsync("C1", "عميل", PartyType.Customer);
            e.Customer2 = await catalog.CreatePartyAsync("C2", "عميل آخر", PartyType.Customer);
            var prod = await catalog.CreateProductAsync("P1", "بلية", unit);
            var wh = await TestStock.SeedAsync(c, prod);
            var pu = (await cat.GetProductWithUnitsAsync(prod))!.Units.First().Id;
            var ss = new SalesInvoiceService(sales, pur, cat, new StockRepository(c), seq, pays, set, uow, clock, audit);
            e.Invoice = await ss.CreateDraftAsync(new CreateSalesInvoiceInput(new DateOnly(2026, 11, 27), e.Customer, null, wh, null, null,
                [new InvoiceLineInput(prod, pu, 1m, saleTotal)]));
            await ss.PostAsync(e.Invoice, new PostSalesOptions());
            return e;
        }
        public Task<Guid> Cheque(decimal amt = 1000m) => Cheques.RecordAsync(ChequeDirection.Incoming, Customer, "123", "بنك مصر", new DateOnly(2026, 12, 10), amt);
        public async ValueTask DisposeAsync() => await Ctx.DisposeAsync();
    }

    // ---- cheques ----
    [Fact] public async Task Collecting_a_cheque_twice_is_refused_and_leaves_no_second_voucher()
    {
        await using var e = await Env.CreateAsync(); var before = await e.Ledger.GetBalanceAsync(e.Customer);
        var id = await e.Cheque(); await e.Cheques.CollectAsync(id, e.Cash);
        await Should.ThrowAsync<DomainException>(() => e.Cheques.CollectAsync(id, e.Cash));
        (await e.Treasury.GetBalanceAsync(e.Cash)).Piastres.ShouldBe(100000);               // not 200000
        (await e.Ledger.GetBalanceAsync(e.Customer)).Piastres.ShouldBe(before.Piastres - 100000);
        (await e.Ctx.PartyPayments.CountAsync()).ShouldBe(1);
    }

    [Fact] public async Task Collecting_a_bounced_cheque_is_refused_and_moves_no_money()
    {
        await using var e = await Env.CreateAsync(); var before = await e.Ledger.GetBalanceAsync(e.Customer);
        var id = await e.Cheque(); await e.Cheques.BounceAsync(id, "رصيد غير كاف");
        await Should.ThrowAsync<DomainException>(() => e.Cheques.CollectAsync(id, e.Cash));
        (await e.Treasury.GetBalanceAsync(e.Cash)).Piastres.ShouldBe(0);
        (await e.Ledger.GetBalanceAsync(e.Customer)).ShouldBe(before);
        (await e.Ctx.PartyPayments.CountAsync()).ShouldBe(0);
    }

    [Fact] public async Task Bouncing_twice_is_refused_and_changes_nothing()
    {
        await using var e = await Env.CreateAsync(); var before = await e.Ledger.GetBalanceAsync(e.Customer);
        var id = await e.Cheque(); await e.Cheques.CollectAsync(id, e.Cash); await e.Cheques.BounceAsync(id, "توقيع");
        await Should.ThrowAsync<DomainException>(() => e.Cheques.BounceAsync(id, "مرة تانية"));
        (await e.Ledger.GetBalanceAsync(e.Customer)).ShouldBe(before);
        (await e.Treasury.GetBalanceAsync(e.Cash)).Piastres.ShouldBe(0);
    }

    [Fact] public async Task Bounce_without_a_reason_after_collection_keeps_the_cheque_collected_and_the_money_in_place()
    {
        await using var e = await Env.CreateAsync(); var before = await e.Ledger.GetBalanceAsync(e.Customer);
        var id = await e.Cheque(); await e.Cheques.CollectAsync(id, e.Cash);
        await Should.ThrowAsync<DomainException>(() => e.Cheques.BounceAsync(id, " "));
        (await e.Cheques.ListAsync(partyId: e.Customer)).Single().Status.ShouldBe(ChequeStatus.Collected);
        (await e.Treasury.GetBalanceAsync(e.Cash)).Piastres.ShouldBe(100000);               // voucher must not be voided by a refused bounce
        (await e.Ledger.GetBalanceAsync(e.Customer)).Piastres.ShouldBe(before.Piastres - 100000);
    }

    [Fact] public async Task Unknown_cheque_and_unknown_party_are_refused()
    {
        await using var e = await Env.CreateAsync();
        await Should.ThrowAsync<DomainException>(() => e.Cheques.CollectAsync(Guid.NewGuid(), e.Cash));
        await Should.ThrowAsync<DomainException>(() => e.Cheques.BounceAsync(Guid.NewGuid(), "x"));
        await Should.ThrowAsync<DomainException>(() => e.Cheques.RecordAsync(ChequeDirection.Incoming, Guid.NewGuid(), "1", "b", new DateOnly(2026, 12, 1), 10m));
    }

    [Fact] public async Task Collected_cheque_is_no_longer_pending_or_due_soon()
    {
        await using var e = await Env.CreateAsync();
        var id = await e.Cheques.RecordAsync(ChequeDirection.Incoming, e.Customer, "9", "بنك", new DateOnly(2026, 11, 28), 100m);
        (await e.Cheques.GetDueSoonAsync(3)).Count.ShouldBe(1);
        await e.Cheques.CollectAsync(id, e.Cash);
        (await e.Cheques.GetDueSoonAsync(3)).ShouldBeEmpty();
    }

    // ---- expenses ----
    [Fact] public async Task Voiding_an_expense_twice_or_with_no_reason_is_refused_and_does_not_double_credit_the_treasury()
    {
        await using var e = await Env.CreateAsync();
        var id = await e.Expenses.RecordAsync(new DateOnly(2026, 11, 27), e.Category, 300m, e.Cash);
        await Should.ThrowAsync<DomainException>(() => e.Expenses.VoidAsync(id, " "));
        (await e.Treasury.GetBalanceAsync(e.Cash)).Piastres.ShouldBe(-30000);
        await e.Expenses.VoidAsync(id, "خطأ");
        await Should.ThrowAsync<DomainException>(() => e.Expenses.VoidAsync(id, "تاني"));
        (await e.Treasury.GetBalanceAsync(e.Cash)).Piastres.ShouldBe(0);
        await Should.ThrowAsync<DomainException>(() => e.Expenses.VoidAsync(Guid.NewGuid(), "x"));
    }

    [Fact] public async Task Voided_expense_is_hidden_by_default_and_audited()
    {
        await using var e = await Env.CreateAsync();
        var id = await e.Expenses.RecordAsync(new DateOnly(2026, 11, 27), e.Category, 300m, e.Cash);
        await e.Expenses.VoidAsync(id, "خطأ");
        (await e.Expenses.ListAsync()).ShouldBeEmpty();
        (await e.Expenses.GetTotalsByCategoryAsync()).ShouldBeEmpty();
        (await e.Ctx.AuditLogs.CountAsync(a => a.Action == "Expense.Void")).ShouldBe(1);
    }

    // ---- allocation guards ----
    [Fact] public async Task Allocation_above_the_invoice_remaining_is_refused_and_consumes_no_number()
    {
        await using var e = await Env.CreateAsync(1500m);
        await Should.ThrowAsync<DomainException>(() => e.Pay.CreateAsync(new DateOnly(2026, 11, 27), e.Customer, PaymentDirection.Receipt,
            2000m, e.Cash, [new AllocationInput(DocumentKind.SalesInvoice, e.Invoice, 1501m)]));
        (await e.Ctx.PartyPayments.CountAsync()).ShouldBe(0);
        (await e.Treasury.GetBalanceAsync(e.Cash)).Piastres.ShouldBe(0);
        var ok = await e.Pay.CreateAsync(new DateOnly(2026, 11, 27), e.Customer, PaymentDirection.Receipt, 500m, e.Cash,
            [new AllocationInput(DocumentKind.SalesInvoice, e.Invoice, 500m)]);
        (await e.Ctx.PartyPayments.SingleAsync(p => p.Id == ok)).Number.ShouldBe("1");
    }

    [Fact] public async Task Allocation_to_another_customers_invoice_or_wrong_direction_is_refused()
    {
        await using var e = await Env.CreateAsync();
        await Should.ThrowAsync<DomainException>(() => e.Pay.CreateAsync(new DateOnly(2026, 11, 27), e.Customer2, PaymentDirection.Receipt,
            100m, e.Cash, [new AllocationInput(DocumentKind.SalesInvoice, e.Invoice, 100m)]));
        await Should.ThrowAsync<DomainException>(() => e.Pay.CreateAsync(new DateOnly(2026, 11, 27), e.Customer, PaymentDirection.Disbursement,
            100m, e.Cash, [new AllocationInput(DocumentKind.SalesInvoice, e.Invoice, 100m)]));
        (await e.Ctx.PartyPayments.CountAsync()).ShouldBe(0);
    }

    [Fact] public async Task Two_allocations_cannot_together_exceed_the_invoice_and_voiding_one_frees_its_share()
    {
        await using var e = await Env.CreateAsync(1000m);
        var a = await e.Pay.CreateAsync(new DateOnly(2026, 11, 27), e.Customer, PaymentDirection.Receipt, 600m, e.Cash,
            [new AllocationInput(DocumentKind.SalesInvoice, e.Invoice, 600m)]);
        await Should.ThrowAsync<DomainException>(() => e.Pay.CreateAsync(new DateOnly(2026, 11, 27), e.Customer, PaymentDirection.Receipt, 500m, e.Cash,
            [new AllocationInput(DocumentKind.SalesInvoice, e.Invoice, 500m)]));
        await e.Pay.VoidAsync(a, "خطأ");
        var inv = await new SalesInvoiceRepository(e.Ctx).GetWithLinesAsync(e.Invoice);
        inv!.PaidAmount.Piastres.ShouldBe(0);
        await e.Pay.CreateAsync(new DateOnly(2026, 11, 27), e.Customer, PaymentDirection.Receipt, 1000m, e.Cash,
            [new AllocationInput(DocumentKind.SalesInvoice, e.Invoice, 1000m)]);
    }

    [Fact] public async Task Allocation_to_a_voided_invoice_is_refused()
    {
        await using var e = await Env.CreateAsync();
        var ss = new SalesInvoiceService(new SalesInvoiceRepository(e.Ctx), new PurchaseInvoiceRepository(e.Ctx), new CatalogRepository(e.Ctx),
            new StockRepository(e.Ctx), new DocumentSequenceRepository(e.Ctx), new PartyPaymentRepository(e.Ctx), new SettingsRepository(e.Ctx),
            new UnitOfWork(e.Ctx), new FixedClock(new DateTime(2026, 11, 27, 10, 0, 0, DateTimeKind.Utc)));
        await ss.VoidAsync(e.Invoice, "خطأ");
        await Should.ThrowAsync<DomainException>(() => e.Pay.CreateAsync(new DateOnly(2026, 11, 27), e.Customer, PaymentDirection.Receipt,
            100m, e.Cash, [new AllocationInput(DocumentKind.SalesInvoice, e.Invoice, 100m)]));
    }
}
