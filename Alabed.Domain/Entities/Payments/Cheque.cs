using Alabed.Domain.Common;

namespace Alabed.Domain.Entities.Payments;

/// <summary>
/// Incoming/outgoing cheque (BNK-02): bank cheque number, bank name, due date, amount and a
/// status (pending / collected / bounced). An incoming cheque does NOT reduce the customer's
/// debt while pending - it shows as a pending "شيكات تحت التحصيل" line in the statement
/// (PO-05). Collection moves the money to a bank/treasury method through a real receipt
/// voucher (BNK-04); a bounce removes the pending amount and records the reason (T-BNK-02b).
/// </summary>
public class Cheque
{
    public Guid Id { get; private set; }
    public ChequeDirection Direction { get; private set; }
    public Guid PartyId { get; private set; }

    /// <summary>The bank's cheque number, as printed on the paper.</summary>
    public string ChequeNumber { get; private set; }
    public string BankName { get; private set; }
    public DateOnly DueDate { get; private set; }
    public Money Amount { get; private set; }
    public string? Notes { get; private set; }

    public ChequeStatus Status { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? CollectedAt { get; private set; }
    public Guid? CollectedMethodId { get; private set; }
    public Guid? CollectionPaymentId { get; private set; }
    public DateTime? BouncedAt { get; private set; }
    public string? BounceReason { get; private set; }

    private Cheque()
    {
        ChequeNumber = string.Empty;
        BankName = string.Empty;
    }

    public Cheque(
        ChequeDirection direction, Guid partyId, string chequeNumber, string bankName,
        DateOnly dueDate, Money amount, string? notes = null, DateTime? createdAt = null)
    {
        if (partyId == Guid.Empty)
            throw new ArgumentException("Party is required.", nameof(partyId));
        if (string.IsNullOrWhiteSpace(chequeNumber))
            throw new ArgumentException("Cheque number is required.", nameof(chequeNumber));
        if (string.IsNullOrWhiteSpace(bankName))
            throw new ArgumentException("Bank name is required.", nameof(bankName));
        if (amount.IsZero || amount.IsNegative)
            throw new ArgumentException("Cheque amount must be greater than zero.", nameof(amount));

        Id = Guid.NewGuid();
        Direction = direction;
        PartyId = partyId;
        ChequeNumber = chequeNumber.Trim();
        BankName = bankName.Trim();
        DueDate = dueDate;
        Amount = amount;
        Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        Status = ChequeStatus.Pending;
        CreatedAt = createdAt ?? DateTime.UtcNow;
    }

    /// <summary>BNK-04: collection creates a real voucher; this records its link and the target method.</summary>
    public void MarkCollected(Guid paymentMethodId, Guid paymentId, DateTime collectedAt)
    {
        if (Status != ChequeStatus.Pending)
            throw new DomainException("لا يمكن تحصيل شيك غير معلق.");

        Status = ChequeStatus.Collected;
        CollectedAt = collectedAt;
        CollectedMethodId = paymentMethodId;
        CollectionPaymentId = paymentId;
    }

    /// <summary>
    /// T-BNK-02b: the cheque disappears from pending and keeps its reason. When it was
    /// already collected, the caller voids the collection voucher first so the debt returns.
    /// </summary>
    public void MarkBounced(string reason, DateTime bouncedAt)
    {
        if (Status == ChequeStatus.Bounced)
            throw new DomainException("الشيك مرتجع بالفعل.");
        if (string.IsNullOrWhiteSpace(reason))
            throw new DomainException("سبب الارتجاع مطلوب.");

        Status = ChequeStatus.Bounced;
        BouncedAt = bouncedAt;
        BounceReason = reason.Trim();
    }
}
