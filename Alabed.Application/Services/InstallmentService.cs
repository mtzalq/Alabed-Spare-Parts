using Alabed.Application.Abstractions;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Invoices;

namespace Alabed.Application.Services;

public sealed record InstallmentInput(DateOnly DueDate, decimal Amount);

/// <summary>
/// PAY-04: an installment schedule on a sales invoice (D-18). The schedule's sum must equal what is still
/// owed on the invoice (total - allocations - returns, the same rule as the aging and the invoice screen);
/// replacing the schedule is allowed while the invoice is not fully paid. Installment status derives from
/// the invoice's paid amount, earliest installment first.
/// </summary>
public class InstallmentService(
    IInstallmentRepository installments,
    ISalesInvoiceRepository salesInvoices,
    IUnitOfWork uow,
    InvoiceBalances? balances = null)
{
    public async Task SetScheduleAsync(
        Guid salesInvoiceId, IReadOnlyList<InstallmentInput> items, CancellationToken ct = default)
    {
        var invoice = await salesInvoices.GetWithLinesAsync(salesInvoiceId, ct)
            ?? throw new DomainException("الفاتورة غير موجودة.");
        if (items.Count == 0)
            throw new DomainException("جدول الأقساط فارغ.");
        foreach (var item in items)
            InputGuards.RequirePositivePounds(item.Amount, "قيمة القسط");

        var total = items.Aggregate(Money.Zero, (sum, i) => sum + Money.FromPounds(i.Amount));
        // Stage 6 (D3): the schedule sums to what is still owed, the same number the screen shows as its basis.
        // A return posted against the invoice lowers both, and a fully returned invoice takes no schedule.
        var owed = balances is null
            ? invoice.Total - invoice.PaidAmount
            : await balances.RemainingAsync(DocumentKind.SalesInvoice, salesInvoiceId, ct);
        if (owed <= Money.Zero)
            throw new DomainException("الفاتورة مدفوعة بالكامل ولا يقبل جدول أقساط.");
        if (total != owed)
            throw new DomainException("مجموع الأقساط لازم يساوي المتبقي على الفاتورة.");

        await installments.DeleteForInvoiceAsync(salesInvoiceId, ct);
        var rows = items.Select((i, n) =>
            new Installment(salesInvoiceId, n + 1, i.DueDate, Money.FromPounds(i.Amount))).ToList();
        await installments.AddRangeAsync(rows, ct);
        await uow.SaveChangesAsync(ct);
    }

    public Task<IReadOnlyList<Installment>> GetScheduleAsync(Guid salesInvoiceId, CancellationToken ct = default) =>
        installments.ListForInvoiceAsync(salesInvoiceId, ct);
}
