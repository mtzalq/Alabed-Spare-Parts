using Microsoft.Extensions.DependencyInjection;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.Cheques;
using Alabed.Presentation.Core.Returns;

namespace Alabed.Composition;

/// <summary>Adapter from the cheques screen to ChequeService. One DI scope per call.</summary>
public sealed class ScopedChequesGateway(IServiceScopeFactory scopes) : IChequesGateway
{
    public async Task<IReadOnlyList<PartyOption>> PartiesAsync(ChequeDirection direction, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var type = direction == ChequeDirection.Incoming ? PartyType.Customer : PartyType.Supplier;
        var all = await s.ServiceProvider.GetRequiredService<ICatalogRepository>().ListPartiesAsync(ct);
        return all.Where(p => p.Type == type && p.IsActive && p.Name != CatalogService.CashCustomerName).OrderBy(p => p.Name).Select(p => new PartyOption(p.Id, p.Name)).ToList();
    }

    public async Task<IReadOnlyList<PaymentMethodOption>> PaymentMethodsAsync(CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        return (await s.ServiceProvider.GetRequiredService<ICatalogRepository>().ListPaymentMethodsAsync(ct)).Where(m => m.IsActive).Select(m => new PaymentMethodOption(m.Id, m.Name, m.IsCash, m.IsActive)).ToList();
    }

    public async Task RecordAsync(ChequeDirection direction, Guid partyId, string number, string bank, DateOnly due, decimal amountPounds, string? notes, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        try { await s.ServiceProvider.GetRequiredService<ChequeService>().RecordAsync(direction, partyId, number, bank, due, amountPounds, notes, ct); }
        catch (ArgumentException ex) { throw new DomainException(ex.Message); }
    }

    public async Task CollectAsync(Guid chequeId, Guid paymentMethodId, CancellationToken ct = default)
    { using var s = scopes.CreateScope(); await s.ServiceProvider.GetRequiredService<ChequeService>().CollectAsync(chequeId, paymentMethodId, ct); }

    public async Task BounceAsync(Guid chequeId, string reason, CancellationToken ct = default)
    { using var s = scopes.CreateScope(); await s.ServiceProvider.GetRequiredService<ChequeService>().BounceAsync(chequeId, reason, ct); }

    public async Task<IReadOnlyList<Presentation.Core.Cheques.ChequeRow>> ListAsync(ChequeStatus? status, int? dueWithinDays, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var svc = s.ServiceProvider.GetRequiredService<ChequeService>();
        var today = DateOnly.FromDateTime(DateTime.Now);
        // Due-soon uses the shop's local date (not UTC) so the answer is right just after midnight in Cairo.
        var list = dueWithinDays is { } d
            ? (await svc.ListAsync(null, ChequeStatus.Pending, null, ct)).Where(c => c.DueDate <= today.AddDays(d)).ToList()
            : await svc.ListAsync(null, status, null, ct);
        var parties = (await s.ServiceProvider.GetRequiredService<ICatalogRepository>().ListPartiesAsync(ct)).ToDictionary(p => p.Id, p => p.Name);
        return list.OrderBy(c => c.DueDate).ThenBy(c => c.CreatedAt)
            .Select(c => new Presentation.Core.Cheques.ChequeRow(c.Id, c.Direction, parties.GetValueOrDefault(c.PartyId, ""), c.ChequeNumber, c.BankName, c.DueDate, c.Amount,
                c.Status, c.Notes, c.BounceReason, c.DueDate.DayNumber - today.DayNumber)).ToList();
    }
}
