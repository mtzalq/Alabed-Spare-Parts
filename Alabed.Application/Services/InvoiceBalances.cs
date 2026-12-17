using Alabed.Application.Abstractions;
using Alabed.Domain.Common;

namespace Alabed.Application.Services;

/// <summary>
/// Stage 6 (D3): the one place that answers "what is still owed on this invoice".
///
/// The owner sees this number on the invoice screen, on the printed invoice, in the history list, in the
/// aging report and on the installments basis. Before this class every one of them computed
/// <c>Total - PaidAmount</c> itself, and a sales return never touched <c>PaidAmount</c>, so a 1,000.00
/// invoice with 200.00 returned showed 1,000.00 on the screen and 800.00 in the aging.
///
/// The rule: remaining = total - allocations - returns posted against this invoice. <c>PaidAmount</c> keeps
/// its meaning (money actually allocated by the payment engine, PO-20) and stays the payment engine's to
/// write; returns are counted here, once, for everybody.
/// </summary>
public sealed class InvoiceBalances(
    ISalesInvoiceRepository salesInvoices,
    IPurchaseInvoiceRepository purchaseInvoices,
    IPartyPaymentRepository payments,
    ISalesReturnRepository? salesReturns = null,
    IPurchaseReturnRepository? purchaseReturns = null)
{
    /// <summary>The rule itself, for callers that already hold the three numbers.</summary>
    public static Money Remaining(Money total, Money allocated, Money returned) => total - allocated - returned;

    /// <summary>What is still owed on one invoice, or <see cref="Money.Zero"/> when it is closed.</summary>
    public async Task<Money> RemainingAsync(DocumentKind kind, Guid invoiceId, CancellationToken ct = default)
    {
        if (kind == DocumentKind.SalesInvoice)
        {
            var invoice = await salesInvoices.GetWithLinesAsync(invoiceId, ct);
            if (invoice is null || invoice.Status != DocumentStatus.Posted) return Money.Zero;
            var allocated = await payments.GetAllocatedTotalAsync(DocumentKind.SalesInvoice, invoiceId, ct);
            var returned = salesReturns is null ? Money.Zero : await ReturnedAsync(salesReturns, invoiceId, ct);
            var remaining = Remaining(invoice.Total, allocated, returned);
            return remaining < Money.Zero ? Money.Zero : remaining;
        }

        if (kind == DocumentKind.PurchaseInvoice)
        {
            var invoice = await purchaseInvoices.GetWithLinesAsync(invoiceId, ct);
            if (invoice is null || invoice.Status != DocumentStatus.Posted) return Money.Zero;
            var allocated = await payments.GetAllocatedTotalAsync(DocumentKind.PurchaseInvoice, invoiceId, ct);
            var returned = purchaseReturns is null ? Money.Zero : await ReturnedAsync(purchaseReturns, invoiceId, ct);
            var remaining = Remaining(invoice.GrandTotal, allocated, returned);
            return remaining < Money.Zero ? Money.Zero : remaining;
        }

        throw new DomainException("الرصيد المتبقي بيتحسب لفواتير البيع والشراء بس.");
    }

    private static async Task<Money> ReturnedAsync(ISalesReturnRepository repo, Guid invoiceId, CancellationToken ct) =>
        (await repo.ListPostedAsync(null, ct)).Where(r => r.SalesInvoiceId == invoiceId)
            .Aggregate(Money.Zero, (sum, r) => sum + r.Total);

    private static async Task<Money> ReturnedAsync(IPurchaseReturnRepository repo, Guid invoiceId, CancellationToken ct) =>
        (await repo.ListPostedAsync(null, ct)).Where(r => r.PurchaseInvoiceId == invoiceId)
            .Aggregate(Money.Zero, (sum, r) => sum + r.Total);
}
