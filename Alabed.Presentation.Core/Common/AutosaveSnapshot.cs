namespace Alabed.Presentation.Core.Common;

/// <summary>Where the raw screen-state snapshot for crash recovery lives. Writes must be atomic:
/// a crash mid-write leaves the previous valid snapshot, never a torn file.</summary>
public interface IAutosaveStore
{
    Task SaveAsync(string screen, string json, CancellationToken ct = default);
    Task<string?> LoadAsync(string screen, CancellationToken ct = default);
    void Clear(string screen);
}

/// <summary>One committed line in the raw crash-recovery snapshot. Typed thousandths/piastres for sales;
/// the raw typed texts for purchases, so a half-edited cell comes back exactly as it was.</summary>
public sealed record AutosaveLineSnapshot(
    Guid ProductId, Guid ProductUnitId, string ProductName, string UnitName,
    long QuantityThousandths, long PricePiastres, long DiscountPercentHundredths,
    string? QuantityText, string? PriceText);

/// <summary>The half-typed staging row: a product was picked (or is being typed) but Enter was not pressed yet.</summary>
public sealed record AutosaveStagedSnapshot(
    Guid ProductId, Guid ProductUnitId, string ProductName, string UnitName, string QtyText, string PriceText);

/// <summary>
/// The whole invoice screen as the user left it ("القيها زي مهيا علي آخر حالة"): header fields, committed
/// lines, the half-typed staging row and the search box. No validation runs on autosave — this is screen
/// state, not a document. Sales uses the discount/received fields; purchases the supplier/notes/paid ones.
/// </summary>
public sealed record AutosaveSnapshot(
    string Screen,
    Guid? DraftId,
    string DateText,
    string TimeText,
    Guid? PartyId,
    string PartyName,
    IReadOnlyList<AutosaveLineSnapshot> Lines,
    AutosaveStagedSnapshot? Staged,
    string SearchText,
    // sales header
    int DiscountMode = 0,
    long DiscountPercentHundredths = 0,
    long DiscountPiastres = 0,
    string ReceivedText = "",
    // purchase header
    string SupplierInvoiceNumber = "",
    string Notes = "",
    string ShippingText = "",
    string PaidText = "",
    Guid? PaymentMethodId = null,
    DateTime SavedAtUtc = default, Guid? WarehouseId = null);
