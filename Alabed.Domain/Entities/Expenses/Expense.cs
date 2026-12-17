using Alabed.Domain.Common;

namespace Alabed.Domain.Entities.Expenses;

/// <summary>
/// Expense voucher (EXP-02): category (text, user-editable list - EXP-04/PO-29), amount,
/// date, payment method (treasury or bank), notes. Recorded immediately - it deducts from
/// the treasury at once and feeds the income statement under its category. Void keeps it
/// visible with its reason and removes its effect (PO-21).
/// </summary>
public class Expense
{
    public Guid Id { get; private set; }

    /// <summary>Continuous number at recording (PO-04); voided numbers stay consumed.</summary>
    public string? Number { get; private set; }

    public DateOnly Date { get; private set; }
    public Guid CategoryId { get; private set; }
    public Money Amount { get; private set; }
    public Guid PaymentMethodId { get; private set; }
    public string? Notes { get; private set; }

    public DocumentStatus Status { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? VoidedAt { get; private set; }
    public string? VoidReason { get; private set; }

    private Expense() { }

    public Expense(
        DateOnly date,
        Guid categoryId,
        Money amount,
        Guid paymentMethodId,
        string? notes = null,
        DateTime? createdAt = null)
    {
        if (categoryId == Guid.Empty)
            throw new ArgumentException("Category is required.", nameof(categoryId));
        if (paymentMethodId == Guid.Empty)
            throw new ArgumentException("Payment method is required.", nameof(paymentMethodId));
        if (amount.IsZero || amount.IsNegative)
            throw new ArgumentException("Expense amount must be greater than zero.", nameof(amount));

        Id = Guid.NewGuid();
        Date = date;
        CategoryId = categoryId;
        Amount = amount;
        PaymentMethodId = paymentMethodId;
        Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        Status = DocumentStatus.Posted;
        CreatedAt = createdAt ?? DateTime.UtcNow;
    }

    public void SetNumber(string number) => Number = number;

    public void Void(string reason, DateTime voidedAt)
    {
        if (Status == DocumentStatus.Voided)
            throw new DomainException("The expense is already voided.");
        if (string.IsNullOrWhiteSpace(reason))
            throw new DomainException("Void reason is required.");

        Status = DocumentStatus.Voided;
        VoidedAt = voidedAt;
        VoidReason = reason.Trim();
    }
}
