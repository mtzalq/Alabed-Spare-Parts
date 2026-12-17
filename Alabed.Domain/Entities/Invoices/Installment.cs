using Alabed.Domain.Common;

namespace Alabed.Domain.Entities.Invoices;

/// <summary>
/// PAY-04: one installment of a sales invoice's schedule. Coverage is computed from the
/// invoice's paid amount distributed over installments in order, so a payment allocated to
/// the invoice automatically settles the earliest open installment; no separate payment
/// wiring per installment.
/// </summary>
public class Installment
{
    public Guid Id { get; private set; }
    public Guid SalesInvoiceId { get; private set; }
    public int InstallmentNo { get; private set; }
    public DateOnly DueDate { get; private set; }
    public Money Amount { get; private set; }

    private Installment() { }

    public Installment(Guid salesInvoiceId, int installmentNo, DateOnly dueDate, Money amount)
    {
        if (salesInvoiceId == Guid.Empty)
            throw new ArgumentException("Invoice is required.");
        if (amount <= Money.Zero)
            throw new DomainException("قيمة القسط لازم تكون أكبر من صفر.");

        Id = Guid.NewGuid();
        SalesInvoiceId = salesInvoiceId;
        InstallmentNo = installmentNo;
        DueDate = dueDate;
        Amount = amount;
    }
}
