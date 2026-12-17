using Microsoft.Extensions.DependencyInjection;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Presentation.Core.Expenses;
using Alabed.Presentation.Core.Income;
using Alabed.Presentation.Core.Returns;

namespace Alabed.Composition;

/// <summary>Adapter from the misc income screen to IncomeVoucherService (bands are the expense categories). One DI scope per call.</summary>
public sealed class ScopedIncomeGateway(IServiceScopeFactory scopes) : IIncomeGateway
{
    public async Task<IReadOnlyList<CategoryOption>> CategoriesAsync(CancellationToken ct = default)
    { using var s = scopes.CreateScope(); return (await s.ServiceProvider.GetRequiredService<ExpenseService>().ListCategoriesAsync(ct)).Select(c => new CategoryOption(c.Id, c.Name)).ToList(); }

    public async Task<Guid> AddCategoryAsync(string name, CancellationToken ct = default)
    { using var s = scopes.CreateScope(); return await s.ServiceProvider.GetRequiredService<ExpenseService>().AddCategoryAsync(name, ct); }

    public async Task<IReadOnlyList<PaymentMethodOption>> PaymentMethodsAsync(CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        return (await s.ServiceProvider.GetRequiredService<ICatalogRepository>().ListPaymentMethodsAsync(ct)).Where(m => m.IsActive).Select(m => new PaymentMethodOption(m.Id, m.Name, m.IsCash, m.IsActive)).ToList();
    }

    public async Task<string> RecordAsync(DateOnly date, Guid categoryId, decimal amountPounds, Guid paymentMethodId, string? notes, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var svc = s.ServiceProvider.GetRequiredService<IncomeVoucherService>();
        var id = await svc.RecordAsync(date, categoryId, amountPounds, paymentMethodId, notes, ct);
        return (await s.ServiceProvider.GetRequiredService<IIncomeVoucherRepository>().GetAsync(id, ct))?.Number ?? "";
    }

    public async Task VoidAsync(Guid expenseId, string reason, CancellationToken ct = default)
    { using var s = scopes.CreateScope(); await s.ServiceProvider.GetRequiredService<IncomeVoucherService>().VoidAsync(expenseId, reason, ct); }

    public async Task<IReadOnlyList<IncomeRow>> ListAsync(DateOnly? from, DateOnly? to, bool includeVoided, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var cats = (await s.ServiceProvider.GetRequiredService<ExpenseService>().ListCategoriesAsync(ct)).ToDictionary(c => c.Id, c => c.Name);
        var methods = (await s.ServiceProvider.GetRequiredService<ICatalogRepository>().ListPaymentMethodsAsync(ct)).ToDictionary(m => m.Id, m => m.Name);
        var list = await s.ServiceProvider.GetRequiredService<IncomeVoucherService>().ListAsync(from, to, null, includeVoided, ct);
        return list.OrderByDescending(e => e.Date).ThenByDescending(e => e.CreatedAt)
            .Select(e => new IncomeRow(e.Id, e.Number ?? "", e.Date, cats.GetValueOrDefault(e.CategoryId, ""), e.Amount, methods.GetValueOrDefault(e.PaymentMethodId, ""), e.Notes,
                e.Status == Alabed.Domain.Common.DocumentStatus.Voided, e.VoidReason)).ToList();
    }
}
