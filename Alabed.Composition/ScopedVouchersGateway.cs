using Microsoft.Extensions.DependencyInjection;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.Returns;
using Alabed.Presentation.Core.Vouchers;
using Alabed.Printing;

namespace Alabed.Composition;

/// <summary>Adapter from the receipt/payment voucher screens to PaymentService. One DI scope per call.</summary>
public sealed class ScopedVouchersGateway(IServiceScopeFactory scopes) : IVouchersGateway
{
    public async Task<IReadOnlyList<VoucherParty>> PartiesAsync(PaymentDirection direction, string? query, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var sp = s.ServiceProvider;
        var cash = await sp.GetRequiredService<CatalogService>().GetOrCreateCashCustomerAsync(ct);
        var want = direction == PaymentDirection.Receipt ? PartyType.Customer : PartyType.Supplier;
        var words = (query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return (await sp.GetRequiredService<ICatalogRepository>().ListPartiesAsync(ct))
            .Where(p => p.Id != cash && p.IsActive && (p.Type == want || p.Type == PartyType.Both))
            .Where(p => words.All(w => p.Name.Contains(w, StringComparison.OrdinalIgnoreCase) || (p.Phone ?? "").Contains(w)))
            .OrderBy(p => p.Name).Take(200).Select(p => new VoucherParty(p.Id, p.Name)).ToList();
    }

    public async Task<IReadOnlyList<PaymentMethodOption>> PaymentMethodsAsync(CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        return (await s.ServiceProvider.GetRequiredService<ICatalogRepository>().ListPaymentMethodsAsync(ct)).Where(m => m.IsActive).Select(m => new PaymentMethodOption(m.Id, m.Name, m.IsCash, m.IsActive)).ToList();
    }

    /// <summary>Stage 11.2 (D17): the voucher plus the balance before and after it, from the same statement entry.</summary>
    public async Task<VoucherPrintData?> PrintDataAsync(Guid paymentId, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var sp = s.ServiceProvider;
        var p = await sp.GetRequiredService<IPartyPaymentRepository>().GetWithAllocationsAsync(paymentId, ct);
        if (p is null) return null;
        var catalog = sp.GetRequiredService<ICatalogRepository>();
        var method = (await catalog.ListPaymentMethodsAsync(ct)).FirstOrDefault(m => m.Id == p.PaymentMethodId);
        var party = (await catalog.ListPartiesAsync(ct)).FirstOrDefault(x => x.Id == p.PartyId);
        // Same service the DI uses (returns included) and the same statement line, so no second version of the debt.
        var note = await sp.GetRequiredService<PartyLedgerService>()
            .GetDocumentBalanceNoteAsync(p.PartyId, paymentId, ct);
        // The distribution (which invoices this voucher settled) still comes from PaymentService, which owns it.
        var app = await sp.GetRequiredService<PaymentService>().GetPrintModelAsync(paymentId, ct);
        var allocated = (app?.AllocatedTo ?? [])
            .Select(a => new VoucherAllocationRow(a.DocumentNumber, a.DateText, a.Amount.Piastres)).ToList();
        return new VoucherPrintData(p.Number ?? "", p.Date, p.TimeUtc, p.Direction, party?.Name ?? "",
            p.Amount, method?.Name ?? "", p.Notes, null, note.PreviousBalance, note.BalanceAfter,
            p.Status, p.VoidReason, p.VoidedAt, allocated, app?.UnallocatedAmount.Piastres ?? 0);
    }

    public async Task<string> RecordAsync(DateOnly date, Guid partyId, PaymentDirection direction, decimal amountPounds, Guid paymentMethodId, string? notes, CancellationToken ct = default, TimeOnly? time = null)
    {
        using var s = scopes.CreateScope();
        var sp = s.ServiceProvider;
        var id = await sp.GetRequiredService<PaymentService>().CreateAsync(date, partyId, direction, amountPounds, paymentMethodId, [], notes, ct, time);
        return (await sp.GetRequiredService<IPartyPaymentRepository>().GetWithAllocationsAsync(id, ct))?.Number ?? "";
    }

    public async Task VoidAsync(Guid paymentId, string reason, CancellationToken ct = default)
    { using var s = scopes.CreateScope(); await s.ServiceProvider.GetRequiredService<PaymentService>().VoidAsync(paymentId, reason, ct); }

    public async Task<IReadOnlyList<VoucherListRow>> ListAsync(PaymentDirection direction, DateOnly? from, string? numberContains, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var rows = await s.ServiceProvider.GetRequiredService<PaymentService>().ListVouchersAsync(null, direction, from, null, numberContains, 200, ct);
        return rows.Select(r => new VoucherListRow(r.Id, r.Number ?? "", r.Date, r.PartyName ?? "", r.Amount, r.UnallocatedAmount, r.PaymentMethodName ?? "", r.SourceDocumentNumber)).ToList();
    }
}
