using Alabed.Domain.Common;

namespace Alabed.Domain.Entities.Documents;

/// <summary>
/// Continuous document numbering, no prefix; the number is taken at posting time (PO-04).
/// Voided numbers stay consumed and are never reused (v0.2 §5.5).
/// </summary>
public class DocumentSequence
{
    public DocumentKind DocType { get; private set; }
    public long LastNumber { get; private set; }

    private DocumentSequence() { }

    public DocumentSequence(DocumentKind docType)
    {
        DocType = docType;
        LastNumber = 0;
    }

    /// <summary>Allocates the next number. Caller persists in the same transaction as the posting.</summary>
    public long Next()
    {
        LastNumber++;
        return LastNumber;
    }
}
