using Alabed.Application.Abstractions;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Documents;
using Alabed.Domain.Entities.Payments;

namespace Alabed.Application.Services;

/// <summary>
/// Cheques (BNK-02/03/04). Recording a cheque touches nothing: no ledger effect, no
/// treasury effect - it sits pending until collected or bounced (PO-05). Collection runs
/// through PaymentService so numbering, the treasury journal and the party balance all move
/// together; a bounce of an already-collected cheque voids that voucher first, so the
/// party's debt comes back exactly (T-BNK-02b).
/// </summary>
public class ChequeService(
    IChequeRepository cheques,
    ICatalogRepository catalog,
    PaymentService payments,
    IUnitOfWork uow,
    ISystemClock clock,
    IAuditLogRepository? audit = null,
    BusinessDateService? businessDate = null)
{
    private readonly BusinessDateService business = businessDate ?? new BusinessDateService(clock);
    public async Task<Guid> RecordAsync(
        ChequeDirection direction, Guid partyId, string chequeNumber, string bankName,
        DateOnly dueDate, decimal amount, string? notes = null, CancellationToken ct = default)
    {
        _ = await catalog.GetPartyAsync(partyId, ct)
            ?? throw new DomainException("الطرف غير موجود.");
        var number = InputGuards.RequireName(chequeNumber, "رقم الشيك", InputGuards.MaxCodeLength);
        var bank = InputGuards.RequireName(bankName, "اسم البنك");
        InputGuards.GuardNotes(notes);
        var guardedAmount = InputGuards.RequirePositivePounds(amount, "مبلغ الشيك");

        var cheque = new Cheque(
            direction, partyId, number, bank, dueDate,
            guardedAmount, notes, clock.UtcNow);

        await cheques.AddAsync(cheque, ct);
        if (audit is not null)
            await audit.AddAsync(new AuditLog(clock.UtcNow, "Cheque.Record", documentId: cheque.Id), ct);
        await uow.SaveChangesAsync(ct);
        return cheque.Id;
    }

    /// <summary>BNK-04: collect into a bank/treasury method; the customer's debt drops by the amount.</summary>
    public async Task CollectAsync(Guid chequeId, Guid paymentMethodId, CancellationToken ct = default)
    {
        var cheque = await cheques.GetAsync(chequeId, ct)
            ?? throw new DomainException("الشيك غير موجود.");
        _ = await catalog.GetPaymentMethodAsync(paymentMethodId, ct)
            ?? throw new DomainException("طريقة الدفع غير موجودة.");

        // Validate BEFORE touching vouchers: a refused collect must leave no voucher behind.
        if (cheque.Status != ChequeStatus.Pending)
            throw new DomainException("لا يمكن تحصيل شيك غير معلق.");

        // The voucher carries the cheque's amount as an unallocated receipt/disbursement:
        // the party balance moves by exactly the cheque amount (PAY-02 remainder rule).
        var paymentId = await payments.CreateAsync(
            cheque.DueDate, cheque.PartyId,
            cheque.Direction == ChequeDirection.Incoming ? PaymentDirection.Receipt : PaymentDirection.Disbursement,
            cheque.Amount.ToPounds(), paymentMethodId, [],
            notes: $"تحصيل شيك {cheque.ChequeNumber} - {cheque.BankName}", ct: ct);

        cheque.MarkCollected(paymentMethodId, paymentId, clock.UtcNow);
        if (audit is not null)
            await audit.AddAsync(new AuditLog(
                clock.UtcNow, "Cheque.Collect", documentId: cheque.Id,
                linkedDocumentIds: [paymentId]), ct);
        await uow.SaveChangesAsync(ct);
    }

    /// <summary>T-BNK-02b: bounce. Pending: the pending line simply disappears. Collected: the voucher is voided first.</summary>
    public async Task BounceAsync(Guid chequeId, string reason, CancellationToken ct = default)
    {
        var cheque = await cheques.GetAsync(chequeId, ct)
            ?? throw new DomainException("الشيك غير موجود.");

        // Validate BEFORE touching vouchers: a refused bounce must not void anything.
        if (cheque.Status == ChequeStatus.Bounced)
            throw new DomainException("الشيك مرتجع بالفعل.");
        if (string.IsNullOrWhiteSpace(reason))
            throw new DomainException("سبب الارتجاع مطلوب.");

        if (cheque.Status == ChequeStatus.Collected && cheque.CollectionPaymentId is { } paymentId)
            await payments.VoidAsync(paymentId, $"ارتجاع شيك {cheque.ChequeNumber}: {reason}", ct, fromChequeBounce: true);

        cheque.MarkBounced(reason, clock.UtcNow);
        if (audit is not null)
            await audit.AddAsync(new AuditLog(
                clock.UtcNow, "Cheque.Bounce", documentId: cheque.Id, reason: reason), ct);
        await uow.SaveChangesAsync(ct);
    }

    public Task<IReadOnlyList<Cheque>> ListAsync(
        ChequeDirection? direction = null, ChequeStatus? status = null, Guid? partyId = null,
        CancellationToken ct = default) =>
        cheques.ListAsync(direction, status, partyId, ct: ct);

    /// <summary>PO-05: the pending "شيكات تحت التحصيل" line in a party's statement.</summary>
    public async Task<Money> GetPendingIncomingTotalAsync(Guid partyId, CancellationToken ct = default)
    {
        var pending = await cheques.ListAsync(
            ChequeDirection.Incoming, ChequeStatus.Pending, partyId, ct: ct);
        return pending.Aggregate(Money.Zero, (sum, c) => sum + c.Amount);
    }

    /// <summary>BNK-03: pending cheques due within the next days, overdue first.</summary>
    public async Task<IReadOnlyList<Cheque>> GetDueSoonAsync(int withinDays, CancellationToken ct = default)
    {
        var today = await business.TodayAsync(ct);   // PO-67
        return await cheques.ListAsync(
            status: ChequeStatus.Pending, dueBefore: today.AddDays(withinDays), ct: ct);
    }
}
