using Alabed.Presentation.Core.Purchases;

namespace Alabed.Presentation.Core.Revisions;

/// <summary>Adapter: the backend's purchase revision list and diff into the panel's display shapes (same mapping as sales). The diff is the backend's own.</summary>
public sealed class PurchaseRevisionSource(IPurchaseInvoiceGateway gateway) : IRevisionSource
{
    public async Task<IReadOnlyList<RevisionRow>> ListAsync(Guid invoiceId, CancellationToken ct = default)
        => SalesRevisionSource.MapRows(await gateway.ListRevisionsAsync(invoiceId, ct));

    public async Task<RevisionDiff> DiffAsync(Guid invoiceId, int revisionNumber, CancellationToken ct = default)
        => SalesRevisionSource.MapDiff(await gateway.GetRevisionDiffAsync(invoiceId, revisionNumber, ct));
}
