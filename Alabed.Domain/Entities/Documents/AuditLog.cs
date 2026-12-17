using Alabed.Domain.Common;

namespace Alabed.Domain.Entities.Documents;

/// <summary>
/// Minimal audit trail (GEN-10): who/when/action/document/linked documents/reason.
/// Written by the posting engines (post, void, atomic cancel). Rows are never updated.
/// </summary>
public class AuditLog
{
    public Guid Id { get; private set; }
    public DateTime At { get; private set; }
    public Guid? UserId { get; private set; }

    /// <summary>e.g. "SalesInvoice.Post", "SalesInvoice.Void", "SalesInvoice.VoidWithPayments", "Payment.Post", "Payment.Void".</summary>
    public string Action { get; private set; }

    public DocumentKind? DocumentKind { get; private set; }
    public Guid? DocumentId { get; private set; }

    /// <summary>Other documents the action touched (e.g. the payments voided with an invoice), comma-separated ids.</summary>
    public string? LinkedDocumentIds { get; private set; }

    public string? Reason { get; private set; }

    private AuditLog()
    {
        Action = string.Empty;
    }

    public AuditLog(
        DateTime at, string action, Guid? userId = null,
        DocumentKind? documentKind = null, Guid? documentId = null,
        IEnumerable<Guid>? linkedDocumentIds = null, string? reason = null)
    {
        if (string.IsNullOrWhiteSpace(action))
            throw new ArgumentException("Audit action is required.");

        Id = Guid.NewGuid();
        At = at;
        Action = action.Trim();
        UserId = userId;
        DocumentKind = documentKind;
        DocumentId = documentId;
        var linked = linkedDocumentIds?.ToList();
        LinkedDocumentIds = linked is { Count: > 0 } ? string.Join(',', linked) : null;
        Reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
    }
}
