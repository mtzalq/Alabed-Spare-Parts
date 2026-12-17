using Alabed.Domain.Common;

namespace Alabed.Domain.Entities.Payments;

/// <summary>
/// Receipt/payment voucher (PAY-01, v0.3 section 6). One payment can be allocated across
/// invoices; the unallocated remainder stays as a balance on the party's account. A payment
/// is voided with a reason, never deleted (PO-21 applied to vouchers, PO-29 idea 19).
/// </summary>
public class PartyPayment
{
    private readonly List<PaymentAllocation> _allocations = [];

    public Guid Id { get; private set; }
    public string? Number { get; private set; }
    public DateOnly Date { get; private set; }

    /// <summary>Time of day of the voucher: the picked wall-clock time, stored as-is (schema v12). Null on rows predating v12 until backfilled.</summary>
    public TimeOnly? TimeUtc { get; private set; }
    public Guid PartyId { get; private set; }
    public PaymentDirection Direction { get; private set; }
    public Money Amount { get; private set; }
    public Guid PaymentMethodId { get; private set; }
    public string? Notes { get; private set; }
    public DocumentStatus Status { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? VoidedAt { get; private set; }
    public string? VoidReason { get; private set; }

    public IReadOnlyCollection<PaymentAllocation> Allocations => _allocations.AsReadOnly();

    public Money AllocatedAmount =>
        _allocations.Aggregate(Money.Zero, (sum, a) => sum + a.Amount);

    /// <summary>Unallocated remainder: stays as a credit balance on the account (PAY-02).</summary>
    public Money UnallocatedAmount => Amount - AllocatedAmount;

    private PartyPayment() { }

    public PartyPayment(
        DateOnly date,
        Guid partyId,
        PaymentDirection direction,
        Money amount,
        Guid paymentMethodId,
        string? number = null,
        string? notes = null,
        DateTime? createdAt = null,
        TimeOnly? timeUtc = null)
    {
        if (partyId == Guid.Empty)
            throw new ArgumentException("Party is required.", nameof(partyId));

        if (paymentMethodId == Guid.Empty)
            throw new ArgumentException("Payment method is required.", nameof(paymentMethodId));

        if (amount.IsZero || amount.IsNegative)
            throw new ArgumentException("Payment amount must be greater than zero.", nameof(amount));

        Id = Guid.NewGuid();
        Date = date;
        PartyId = partyId;
        Direction = direction;
        Amount = amount;
        PaymentMethodId = paymentMethodId;
        Number = string.IsNullOrWhiteSpace(number) ? null : number.Trim();
        Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        Status = DocumentStatus.Posted;
        CreatedAt = createdAt ?? DateTime.UtcNow;
        TimeUtc = timeUtc;
    }

    /// <summary>Numbers the voucher after all allocations validated (PO-04: no number consumed on a refused voucher).</summary>
    public void AssignNumber(string number)
    {
        if (Status != DocumentStatus.Posted)
            throw new DomainException("Cannot number a voided payment.");
        if (Number is not null)
            throw new DomainException("The payment already has a number.");
        if (string.IsNullOrWhiteSpace(number))
            throw new DomainException("Number is required.");
        Number = number.Trim();
    }

    public void AddAllocation(Guid allocationId, DocumentKind invoiceKind, Guid invoiceId, Money amount)
    {
        if (Status != DocumentStatus.Posted)
            throw new DomainException("Cannot allocate a voided payment.");

        if (invoiceKind != DocumentKind.SalesInvoice && invoiceKind != DocumentKind.PurchaseInvoice)
            throw new DomainException("Allocations target sales or purchase invoices.");

        if (amount.IsZero || amount.IsNegative)
            throw new DomainException("Allocation amount must be greater than zero.");

        if (AllocatedAmount + amount > Amount)
            throw new DomainException("Allocations cannot exceed the payment amount.");

        _allocations.Add(new PaymentAllocation(allocationId, Id, invoiceKind, invoiceId, amount));
    }

    public void RemoveAllocation(Guid allocationId)
    {
        if (Status != DocumentStatus.Posted)
            throw new DomainException("Cannot change allocations on a voided payment.");

        var allocation = _allocations.FirstOrDefault(a => a.Id == allocationId)
            ?? throw new DomainException("Allocation not found.");
        _allocations.Remove(allocation);
    }

    public void Void(string reason, DateTime voidedAt)
    {
        if (Status == DocumentStatus.Voided)
            throw new DomainException("The payment is already voided.");

        if (string.IsNullOrWhiteSpace(reason))
            throw new DomainException("Void reason is required.");

        Status = DocumentStatus.Voided;
        VoidedAt = voidedAt;
        VoidReason = reason.Trim();
    }
}

/// <summary>Allocation of part of a payment to a specific invoice (PAY-02).</summary>
public class PaymentAllocation
{
    public Guid Id { get; private set; }
    public Guid PaymentId { get; private set; }
    public DocumentKind InvoiceKind { get; private set; }
    public Guid InvoiceId { get; private set; }
    public Money Amount { get; private set; }

    private PaymentAllocation() { }

    internal PaymentAllocation(Guid id, Guid paymentId, DocumentKind invoiceKind, Guid invoiceId, Money amount)
    {
        if (invoiceId == Guid.Empty)
            throw new ArgumentException("Invoice is required.", nameof(invoiceId));

        Id = id == Guid.Empty ? Guid.NewGuid() : id;
        PaymentId = paymentId;
        InvoiceKind = invoiceKind;
        InvoiceId = invoiceId;
        Amount = amount;
    }
}
