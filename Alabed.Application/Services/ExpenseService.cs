using Alabed.Application.Abstractions;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Documents;
using Alabed.Domain.Entities.Expenses;

namespace Alabed.Application.Services;

/// <summary>Income-statement feed: posted expense totals grouped by category (EXP-02, T-EXP-02a).</summary>
public sealed record ExpenseCategoryTotal(Guid CategoryId, string CategoryName, Money Total);

/// <summary>
/// Expense vouchers (EXP-01/02/04). Recording is immediate: the voucher is posted at once,
/// deducts from the treasury (see TreasuryJournalService) and feeds the income statement
/// under its category. Categories are a user-editable text list (PO-29 idea 18); adding an
/// existing name returns the same category. A refused voucher consumes no number (PO-04);
/// a voided one keeps its number and its reason (PO-21).
/// </summary>
public class ExpenseService(
    IExpenseRepository expenses,
    IExpenseCategoryRepository categories,
    ICatalogRepository catalog,
    IDocumentSequenceRepository sequences,
    IUnitOfWork uow,
    ISystemClock clock,
    IAuditLogRepository? audit = null)
{
    public Task<IReadOnlyList<ExpenseCategory>> ListCategoriesAsync(CancellationToken ct = default) =>
        categories.ListAsync(ct);

    /// <summary>Adds a category, or returns the existing one when the normalized name matches (no duplicates).</summary>
    public async Task<Guid> AddCategoryAsync(string name, CancellationToken ct = default)
    {
        var normalized = NormalizeName(name);
        var existing = await categories.FindByNameAsync(normalized, ct);
        if (existing is not null)
            return existing.Id;

        var category = new ExpenseCategory(normalized);
        await categories.AddAsync(category, ct);
        await uow.SaveChangesAsync(ct);
        return category.Id;
    }

    public async Task<Guid> RecordAsync(
        DateOnly date, Guid categoryId, decimal amount, Guid paymentMethodId,
        string? notes = null, CancellationToken ct = default)
    {
        // Validate BEFORE numbering: a refused voucher consumes no number (PO-04).
        var guardedAmount = InputGuards.RequirePositivePounds(amount, "مبلغ المصروف");
        InputGuards.GuardNotes(notes);
        _ = await categories.GetAsync(categoryId, ct)
            ?? throw new DomainException("بند المصروف غير موجود.");
        _ = await catalog.GetPaymentMethodAsync(paymentMethodId, ct)
            ?? throw new DomainException("طريقة الدفع غير موجودة.");

        var expense = new Expense(
            date, categoryId, guardedAmount, paymentMethodId, notes, clock.UtcNow);

        var number = await sequences.NextNumberAsync(DocumentKind.ExpenseVoucher, ct);
        expense.SetNumber(number.ToString());

        await expenses.AddAsync(expense, ct);
        if (audit is not null)
            await audit.AddAsync(new AuditLog(
                clock.UtcNow, "Expense.Record", documentKind: DocumentKind.ExpenseVoucher,
                documentId: expense.Id), ct);
        await uow.SaveChangesAsync(ct);
        return expense.Id;
    }

    public async Task VoidAsync(Guid expenseId, string reason, CancellationToken ct = default)
    {
        var expense = await expenses.GetAsync(expenseId, ct)
            ?? throw new DomainException("سند المصروف غير موجود.");

        expense.Void(reason, clock.UtcNow);
        if (audit is not null)
            await audit.AddAsync(new AuditLog(
                clock.UtcNow, "Expense.Void", documentKind: DocumentKind.ExpenseVoucher,
                documentId: expense.Id, reason: reason), ct);
        await uow.SaveChangesAsync(ct);
    }

    public Task<IReadOnlyList<Expense>> ListAsync(
        DateOnly? from = null, DateOnly? to = null, Guid? categoryId = null,
        bool includeVoided = false, CancellationToken ct = default) =>
        expenses.ListAsync(from, to, categoryId, includeVoided, ct);

    /// <summary>T-EXP-02a: totals per category over posted expenses - the income-statement lines.</summary>
    public async Task<IReadOnlyList<ExpenseCategoryTotal>> GetTotalsByCategoryAsync(
        DateOnly? from = null, DateOnly? to = null, CancellationToken ct = default)
    {
        var posted = await expenses.ListAsync(from, to, ct: ct);
        var names = (await categories.ListAsync(ct)).ToDictionary(c => c.Id, c => c.Name);

        return posted
            .GroupBy(e => e.CategoryId)
            .Select(g => new ExpenseCategoryTotal(
                g.Key,
                names.TryGetValue(g.Key, out var name) ? name : string.Empty,
                g.Aggregate(Money.Zero, (sum, e) => sum + e.Amount)))
            .OrderByDescending(t => t.Total)
            .ToList();
    }

    /// <summary>Trim + collapse internal whitespace (G54 rule) so "كهرباء" and "  كهرباء" are one category.</summary>
    private static string NormalizeName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new DomainException("اسم بند المصروف مطلوب.");
        return string.Join(' ', name.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }
}
