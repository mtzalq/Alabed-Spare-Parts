using Alabed.Domain.Common;

namespace Alabed.Domain.Entities.Documents;

/// <summary>
/// PO-edit: one IMMUTABLE row per edit of a posted invoice. Holds the full before and after snapshot (JSON, versioned),
/// the stock effect actually written, the reason, the revision number (1, 2, ...) and the instant in UTC plus the
/// business-zone wall-clock value at that instant. Revision 0 (the original posting) is not a row: it is the BeforeJson of
/// revision 1, or the current state when no edit exists. Rows are never updated or deleted (database triggers refuse both).
/// </summary>
public class InvoiceRevision
{
    public Guid Id { get; private set; }
    public DocumentKind DocumentKind { get; private set; }
    public Guid DocumentId { get; private set; }
    public int RevisionNo { get; private set; }
    public DateTime AtUtc { get; private set; }
    /// <summary>Business-zone wall-clock of AtUtc, stored once so the UI never converts. Kind is Unspecified.</summary>
    public DateTime ShopLocalTime { get; private set; }
    public string ShopZoneId { get; private set; }
    public string Reason { get; private set; }
    public long TotalAfterPiastres { get; private set; }
    public string BeforeJson { get; private set; }
    public string AfterJson { get; private set; }
    public string StockEffectJson { get; private set; }

    private InvoiceRevision()
    {
        ShopZoneId = Reason = BeforeJson = AfterJson = StockEffectJson = string.Empty;
    }

    public InvoiceRevision(DocumentKind kind, Guid documentId, int revisionNo, DateTime atUtc, DateTime shopLocalTime,
        string shopZoneId, string reason, long totalAfterPiastres, string beforeJson, string afterJson, string stockEffectJson)
    {
        if (revisionNo < 1) throw new ArgumentException("Revision numbers start at 1.");
        if (string.IsNullOrWhiteSpace(reason)) throw new ArgumentException("Reason is required.");
        Id = Guid.NewGuid();
        DocumentKind = kind;
        DocumentId = documentId;
        RevisionNo = revisionNo;
        AtUtc = atUtc;
        ShopLocalTime = DateTime.SpecifyKind(shopLocalTime, DateTimeKind.Unspecified);
        ShopZoneId = shopZoneId;
        Reason = reason.Trim();
        TotalAfterPiastres = totalAfterPiastres;
        BeforeJson = beforeJson;
        AfterJson = afterJson;
        StockEffectJson = stockEffectJson;
    }
}
