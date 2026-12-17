using Alabed.Application.Services;
using Alabed.Presentation.Core.Sales;

namespace Alabed.Presentation.Core.Revisions;

/// <summary>Adapter: the backend's revision list and diff (SalesInvoiceEditService) into the panel's display shapes. The diff is the backend's own, never recomputed here.
/// Shop-local time is shown as stored, never converted.</summary>
public sealed class SalesRevisionSource(ISalesInvoiceGateway gateway) : IRevisionSource
{
    public async Task<IReadOnlyList<RevisionRow>> ListAsync(Guid invoiceId, CancellationToken ct = default)
        => MapRows(await gateway.ListRevisionsAsync(invoiceId, ct));

    public async Task<RevisionDiff> DiffAsync(Guid invoiceId, int revisionNumber, CancellationToken ct = default)
        => MapDiff(await gateway.GetRevisionDiffAsync(invoiceId, revisionNumber, ct));

    /// <summary>Shared with the purchase source: same backend shapes, same display.</summary>
    public static IReadOnlyList<RevisionRow> MapRows(IReadOnlyList<InvoiceRevisionSummary> rows)
        => rows.Select(r => new RevisionRow(r.RevisionNo, Common.AppFormat.Date(DateOnly.FromDateTime(r.ShopLocalTime)) + " " + Common.AppFormat.Time(TimeOnly.FromDateTime(r.ShopLocalTime)), r.Reason ?? "")).ToList();

    public static RevisionDiff MapDiff(InvoiceRevisionDiff d)
    {
        var header = d.HeaderChanges.Select(h => new FieldChange(h.Label, h.Old ?? "—", h.New ?? "—")).ToList();
        if (d.TotalBefore is { } tb && tb != d.TotalAfter) header.Add(new FieldChange("الإجمالي", Sales.Fmt.Money(tb), Sales.Fmt.Money(d.TotalAfter)));
        var lines = d.LineChanges.Select(l => new LineChange(
            l.Status switch { InvoiceLineChangeStatus.Added => LineChangeKind.Added, InvoiceLineChangeStatus.Removed => LineChangeKind.Removed, InvoiceLineChangeStatus.Changed => LineChangeKind.Changed, _ => LineChangeKind.Unchanged },
            l.ProductName, l.NewUnitName ?? l.OldUnitName ?? "",
            l.OldQuantity is { } oq ? Sales.Fmt.Qty(oq) : "", l.NewQuantity is { } nq ? Sales.Fmt.Qty(nq) : "",
            l.OldUnitPrice is { } op ? Sales.Fmt.Money(op) : "", l.NewUnitPrice is { } np ? Sales.Fmt.Money(np) : "",
            l.OldDiscount ?? "", l.NewDiscount ?? "",
            l.OldLineTotal is { } ot ? Sales.Fmt.Money(ot) : "", l.NewLineTotal is { } nt ? Sales.Fmt.Money(nt) : "")).ToList();
        return new RevisionDiff(header, lines);
    }
}
