using Alabed.Domain.Common;
using Alabed.Domain.Entities.Expenses;

namespace Alabed.Domain.Entities.Treasury;

/// <summary>
/// TRE-04: a miscellaneous (non-sales) income voucher - band, amount, date, cashbox/bank,
/// notes. Adds to the treasury immediately on recording; voiding (PO-21) removes the effect
/// but keeps the consumed number and the reason.
/// The band uses the same user-editable category list as expenses (EXP-04 mechanism).
/// </summary>
public class IncomeVoucher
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

    private IncomeVoucher() { }

    public IncomeVoucher(
        DateOnly date, Guid categoryId, Money amount, Guid paymentMethodId,
        string? notes, DateTime createdAt)
    {
        if (categoryId == Guid.Empty)
            throw new ArgumentException("Category is required.", nameof(categoryId));
        if (paymentMethodId == Guid.Empty)
            throw new ArgumentException("Payment method is required.", nameof(paymentMethodId));
        if (amount.IsZero || amount.IsNegative)
            throw new DomainException("مبلغ الإيراد يجب أن يكون أكبر من صفر.");

        Id = Guid.NewGuid();
        Date = date;
        CategoryId = categoryId;
        Amount = amount;
        PaymentMethodId = paymentMethodId;
        Notes = notes;
        Status = DocumentStatus.Posted;
        CreatedAt = createdAt;
    }

    public void SetNumber(string number) => Number = number;

    public void Void(string reason, DateTime at)
    {
        if (Status == DocumentStatus.Voided)
            throw new DomainException("السند ملغي بالفعل.");
        if (string.IsNullOrWhiteSpace(reason))
            throw new DomainException("سبب الإلغاء مطلوب.");

        Status = DocumentStatus.Voided;
        VoidedAt = at;
        VoidReason = reason;
    }
}
