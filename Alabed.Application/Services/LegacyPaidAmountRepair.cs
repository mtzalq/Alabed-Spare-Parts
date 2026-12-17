using Alabed.Application.Abstractions;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Invoices;
using Alabed.Domain.Entities.Payments;

namespace Alabed.Application.Services;

/// <summary>
/// Stage 6/9 repair: invoices that carry a stored <c>PaidAmount</c> but no allocation row at all.
///
/// The allocation table is the single source of the debt number, so those old rows would either vanish from
/// the aging or need a silent fallback - and a fallback means two sources of truth again. This tool fixes the
/// data once instead: it writes one receipt voucher per affected invoice, allocated to that invoice for the
/// amount already recorded as paid. Nothing about the invoice's money changes; only the row that was missing
/// gets written.
///
/// <c>apply: false</c> is the default and only reports. Nothing is written until the caller asks for it.
/// </summary>
public sealed class LegacyPaidAmountRepair(
    ISalesInvoiceRepository salesInvoices,
    IPurchaseInvoiceRepository purchaseInvoices,
    IPartyPaymentRepository payments,
    IDocumentSequenceRepository sequences,
    IUnitOfWork uow,
    ISystemClock clock)
{
    public sealed record Refused(Guid InvoiceId, string? Number, string Reason);
    public sealed record Result(
        int InvoicesScanned, int InvoicesNeedingRepair, int VouchersWritten, int InvoicesFixed,
        IReadOnlyList<Refused> RefusedRows, bool Applied);

    /// <summary>
    /// <paramref name="paymentMethodId"/> is the method the repair voucher is recorded against. A repair that
    /// has no method to record money against is refused, not guessed.
    /// </summary>
    public async Task<Result> RunAsync(Guid? paymentMethodId, bool apply = false, CancellationToken ct = default)
    {
        var refused = new List<Refused>();
        var affected = new List<(DocumentKind Kind, Guid Id, string? Number, Guid PartyId, DateOnly Date, Money Paid, Money Total)>();

        foreach (var invoice in await salesInvoices.ListPostedAsync(ct: ct))
        {
            if (invoice.PaidAmount.IsZero) continue;
            if (!(await payments.GetAllocatedTotalAsync(DocumentKind.SalesInvoice, invoice.Id, ct)).IsZero) continue;
            if (invoice.CustomerId is not { } customerId)
            {
                refused.Add(new Refused(invoice.Id, invoice.Number, "فاتورة بيع بدون عميل: مفيش طرف يتسجل عليه السند."));
                continue;
            }
            if (invoice.PaidAmount > invoice.Total)
            {
                refused.Add(new Refused(invoice.Id, invoice.Number,
                    $"مدفوع {invoice.PaidAmount} أكبر من الإجمالي {invoice.Total}: بيانات متعارضة، محتاجة مراجعة يدوية."));
                continue;
            }
            affected.Add((DocumentKind.SalesInvoice, invoice.Id, invoice.Number, customerId, invoice.Date, invoice.PaidAmount, invoice.Total));
        }

        foreach (var invoice in await purchaseInvoices.ListPostedAsync(ct: ct))
        {
            if (invoice.PaidAmount.IsZero) continue;
            if (!(await payments.GetAllocatedTotalAsync(DocumentKind.PurchaseInvoice, invoice.Id, ct)).IsZero) continue;
            if (invoice.SupplierId is not { } supplierId)
            {
                refused.Add(new Refused(invoice.Id, invoice.Number, "فاتورة شراء بدون مورد: مفيش طرف يتسجل عليه السند."));
                continue;
            }
            if (invoice.PaidAmount > invoice.GrandTotal)
            {
                refused.Add(new Refused(invoice.Id, invoice.Number,
                    $"مدفوع {invoice.PaidAmount} أكبر من الإجمالي {invoice.GrandTotal}: بيانات متعارضة، محتاجة مراجعة يدوية."));
                continue;
            }
            affected.Add((DocumentKind.PurchaseInvoice, invoice.Id, invoice.Number, supplierId, invoice.Date, invoice.PaidAmount, invoice.GrandTotal));
        }

        if (!apply)
            return new Result(affected.Count + refused.Count, affected.Count, 0, 0, refused, Applied: false);

        if (affected.Count > 0 && paymentMethodId is null)
            throw new DomainException("اختار طريقة الدفع اللي سندات الإصلاح تتسجل عليها الأول.");

        var written = 0;
        var fixedInvoices = 0;
        foreach (var row in affected)
        {
            var voucher = new PartyPayment(
                row.Date, row.PartyId,
                row.Kind == DocumentKind.SalesInvoice ? PaymentDirection.Receipt : PaymentDirection.Disbursement,
                row.Paid, paymentMethodId!.Value,
                notes: $"إصلاح رصيد مدفوع قديم على الفاتورة {row.Number}",
                createdAt: clock.UtcNow);
            voucher.AddAllocation(Guid.NewGuid(), row.Kind, row.Id, row.Paid);
            var number = await sequences.NextNumberAsync(DocumentKind.PaymentVoucher, ct);
            voucher.AssignNumber(number.ToString());
            await payments.AddAsync(voucher, ct);
            written++;
            fixedInvoices++;
        }

        await uow.SaveChangesAsync(ct);
        return new Result(affected.Count + refused.Count, affected.Count, written, fixedInvoices, refused, Applied: true);
    }
}
