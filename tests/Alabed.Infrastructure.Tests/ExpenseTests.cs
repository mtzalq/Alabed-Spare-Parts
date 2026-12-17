using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>EXP-01/02/04: categories, immediate posting, treasury effect, income-statement totals (T-EXP-02a).</summary>
public class ExpenseTests
{
    private sealed class Env : IAsyncDisposable
    {
        public required AlabedDbContext Ctx;
        public required ExpenseService Expenses = null!;
        public required TreasuryJournalService Treasury = null!;
        public required Guid Cash;
        public required Guid Category;

        public static async Task<Env> CreateAsync()
        {
            var conn = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
            await conn.OpenAsync();
            var c = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(conn).Options);
            await c.Database.EnsureCreatedAsync();
            var clock = new FixedClock(new DateTime(2026, 11, 27, 10, 0, 0, DateTimeKind.Utc));
            ICatalogRepository cat = new CatalogRepository(c);
            IUnitOfWork uow = new UnitOfWork(c);
            var seq = new DocumentSequenceRepository(c);
            var expRepo = new ExpenseRepository(c);
            var catRepo = new ExpenseCategoryRepository(c);
            IAuditLogRepository audit = new AuditLogRepository(c);
            var catalog = new CatalogService(cat, uow);
            var svc = new ExpenseService(expRepo, catRepo, cat, seq, uow, clock, audit);
            var treasury = new TreasuryJournalService(new PartyPaymentRepository(c), expRepo);

            var cash = await catalog.CreatePaymentMethodAsync("نقدي");
            var category = await svc.AddCategoryAsync("كهرباء");
            return new Env
            {
                Ctx = c, Expenses = svc, Treasury = treasury, Cash = cash, Category = category,
            };
        }

        public async ValueTask DisposeAsync() => await Ctx.DisposeAsync();
    }

    [Fact]
    public async Task T_EXP_02a_expense_drops_treasury_shows_in_journal_and_category_totals()
    {
        await using var e = await Env.CreateAsync();

        await e.Expenses.RecordAsync(new DateOnly(2026, 11, 27), e.Category, 300m, e.Cash);

        // treasury: balance down 300, and the voucher appears in the journal
        (await e.Treasury.GetBalanceAsync(e.Cash)).Piastres.ShouldBe(-30000);
        var journal = await e.Treasury.GetJournalAsync(e.Cash);
        journal.Count.ShouldBe(1);
        journal[0].AmountOut.Piastres.ShouldBe(30000);
        journal[0].RunningBalance.Piastres.ShouldBe(-30000);
        journal[0].Number.ShouldBe("1");

        // income statement: the 300 sits under its category
        var totals = await e.Expenses.GetTotalsByCategoryAsync();
        totals.Count.ShouldBe(1);
        totals[0].CategoryName.ShouldBe("كهرباء");
        totals[0].Total.Piastres.ShouldBe(30000);

        // audit trail
        (await e.Ctx.AuditLogs.CountAsync(a => a.Action == "Expense.Record")).ShouldBe(1);
    }

    [Fact]
    public async Task Void_keeps_the_consumed_number_and_removes_the_effect()
    {
        await using var e = await Env.CreateAsync();

        var first = await e.Expenses.RecordAsync(new DateOnly(2026, 11, 27), e.Category, 300m, e.Cash);
        await e.Expenses.VoidAsync(first, "خطأ في المبلغ");
        var second = await e.Expenses.RecordAsync(new DateOnly(2026, 11, 27), e.Category, 500m, e.Cash);

        // PO-04: the voided number stays consumed
        var all = await e.Expenses.ListAsync(includeVoided: true);
        all.Count.ShouldBe(2);
        all.Single(x => x.Id == first).Number.ShouldBe("1");
        all.Single(x => x.Id == first).Status.ShouldBe(DocumentStatus.Voided);
        all.Single(x => x.Id == second).Number.ShouldBe("2");

        // the voided one has no treasury or income-statement effect
        (await e.Treasury.GetBalanceAsync(e.Cash)).Piastres.ShouldBe(-50000);
        (await e.Expenses.GetTotalsByCategoryAsync()).Single().Total.Piastres.ShouldBe(50000);
    }

    [Fact]
    public async Task Refused_recording_consumes_no_number()
    {
        await using var e = await Env.CreateAsync();

        await Should.ThrowAsync<DomainException>(() =>
            e.Expenses.RecordAsync(new DateOnly(2026, 11, 27), Guid.NewGuid(), 300m, e.Cash));
        await Should.ThrowAsync<DomainException>(() =>
            e.Expenses.RecordAsync(new DateOnly(2026, 11, 27), e.Category, 0m, e.Cash));

        var id = await e.Expenses.RecordAsync(new DateOnly(2026, 11, 27), e.Category, 100m, e.Cash);
        (await e.Expenses.ListAsync()).Single(x => x.Id == id).Number.ShouldBe("1");
    }

    [Fact]
    public async Task Duplicate_category_name_returns_the_same_category()
    {
        await using var e = await Env.CreateAsync();

        var again = await e.Expenses.AddCategoryAsync("  كهرباء  ");
        again.ShouldBe(e.Category);
        (await e.Expenses.ListCategoriesAsync()).Count.ShouldBe(1);
    }
}
