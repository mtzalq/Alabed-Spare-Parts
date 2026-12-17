using Microsoft.Extensions.DependencyInjection;
using Rewaq.Application;
using Rewaq.Application.Services;
using Rewaq.Domain.Common;
using Rewaq.Presentation.Core.History;

namespace Rewaq.Composition;

/// <summary>Adapter from the invoice history screens to SalesInvoiceService / PurchaseInvoiceService. One DI scope per call.</summary>
public sealed class ScopedInvoiceHistoryGateway(IServiceScopeFactory scopes, Rewaq.Presentation.Core.Sales.ISalesInvoiceGateway sales, Rewaq.Presentation.Core.Purchases.IPurchaseInvoiceGateway purchases) : IInvoiceHistoryGateway
{
    public async Task<IReadOnlyList<InvoiceHistoryRow>> ListAsync(InvoiceHistoryKind kind, DocumentStatus? status, DateOnly? from, DateOnly? to, string? numberContains, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var sp = s.ServiceProvider;
        return kind == InvoiceHistoryKind.Sales
            ? await sp.GetRequiredService<SalesInvoiceService>().ListInvoiceHistoryAsync(status, null, from, to, numberContains, 500, ct)
            : await sp.GetRequiredService<PurchaseInvoiceService>().ListInvoiceHistoryAsync(status, null, from, to, numberContains, 500, ct);
    }

    public async Task<EditEligibility?> CanEditAsync(InvoiceHistoryKind kind, Guid invoiceId, CancellationToken ct = default)
        => kind == InvoiceHistoryKind.Sales ? await sales.CanEditAsync(invoiceId, ct) : await purchases.CanEditAsync(invoiceId, ct);

    /// <summary>The preview of one invoice from the history list rides on the same stored-snapshot builders the invoice screens use.</summary>
    public Task<Rewaq.Printing.InvoicePrintModel?> BuildPostedPrintModelAsync(InvoiceHistoryKind kind, Guid invoiceId, CancellationToken ct = default)
        => kind == InvoiceHistoryKind.Sales
            ? sales.BuildPostedPrintModelAsync(invoiceId, ct)
            : purchases.BuildPostedPrintModelAsync(invoiceId, ct);
}
