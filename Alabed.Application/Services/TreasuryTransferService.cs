using Alabed.Application.Abstractions;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Documents;
using Alabed.Domain.Entities.Treasury;

namespace Alabed.Application.Services;

/// <summary>
/// TRE-03/BNK-01: transfer between money containers (cashbox to cashbox, cashbox to bank,
/// bank to bank - all are payment methods). The transfer posts as an out leg on the source
/// and an in leg on the destination in the treasury journal, so balances stay the sum of
/// journal rows. A refused transfer consumes no sequence number (PO-04).
/// Balance sufficiency is not enforced: the owner can record the transfer before recording
/// the receipts that fund it, matching how receipts/disbursements are never blocked.
/// </summary>
public class TreasuryTransferService(
    ITreasuryTransferRepository transfers,
    ICatalogRepository catalog,
    IDocumentSequenceRepository sequences,
    IUnitOfWork uow,
    ISystemClock clock,
    IAuditLogRepository? audit = null)
{
    public async Task<Guid> TransferAsync(
        DateOnly date, Guid fromMethodId, Guid toMethodId, decimal amount,
        string? notes = null, CancellationToken ct = default)
    {
        // Validate BEFORE numbering (PO-04).
        _ = await catalog.GetPaymentMethodAsync(fromMethodId, ct)
            ?? throw new DomainException("خزينة/حساب المصدر غير موجود.");
        _ = await catalog.GetPaymentMethodAsync(toMethodId, ct)
            ?? throw new DomainException("خزينة/حساب الوجهة غير موجود.");
        var guardedAmount = InputGuards.RequirePositivePounds(amount, "مبلغ التحويل");
        InputGuards.GuardNotes(notes);

        var transfer = new TreasuryTransfer(
            date, fromMethodId, toMethodId, guardedAmount, notes, clock.UtcNow);

        var number = await sequences.NextNumberAsync(DocumentKind.TreasuryTransfer, ct);
        transfer.SetNumber(number.ToString());

        await transfers.AddAsync(transfer, ct);
        if (audit is not null)
            await audit.AddAsync(new AuditLog(
                clock.UtcNow, "TreasuryTransfer.Post", documentKind: DocumentKind.TreasuryTransfer,
                documentId: transfer.Id), ct);
        await uow.SaveChangesAsync(ct);
        return transfer.Id;
    }

    public Task<IReadOnlyList<TreasuryTransfer>> ListAsync(
        DateOnly? from = null, DateOnly? to = null, CancellationToken ct = default) =>
        transfers.ListAsync(from, to, ct);
}
