using Microsoft.Extensions.DependencyInjection;
using Alabed.Application;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.History;

namespace Alabed.Composition;

/// <summary>Adapter from the invoice history screens to SalesInvoiceService / PurchaseInvoiceService. One DI scope per call.</summary>
public sealed class ScopedInvoiceHistoryGateway(IServiceScopeFactory scopes, Alabed.Presentation.Core.Sales.ISalesInvoiceGateway sales, Alabed.Presentation.Core.Purchases.IPurchaseInvoiceGateway purchases) : IInvoiceHistoryGateway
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
    public Task<Alabed.Printing.InvoicePrintModel?> BuildPostedPrintModelAsync(InvoiceHistoryKind kind, Guid invoiceId, CancellationToken ct = default)
        => kind == InvoiceHistoryKind.Sales
            ? sales.BuildPostedPrintModelAsync(invoiceId, ct)
            : purchases.BuildPostedPrintModelAsync(invoiceId, ct);
}
