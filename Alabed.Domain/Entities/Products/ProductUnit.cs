using Alabed.Domain.Common;

namespace Alabed.Domain.Entities.Products;

/// <summary>
/// A sellable/purchasable unit of a product with its conversion factor to the base unit (MD-04).
/// Prices removed per D-10: sale prices live in ProductUnitPrice; purchase price comes from invoices.
/// Conversion factor stored as integer thousandths per PO-26.
/// </summary>
public class ProductUnit
{
    public Guid Id { get; private set; }
    public Guid ProductId { get; private set; }
    public Guid UnitId { get; private set; }
    public Quantity ConversionFactor { get; private set; }
    public string? Barcode { get; private set; }

    /// <summary>PO-46: a unit used in any document is archived (hidden from entry), never deleted.</summary>
    public bool IsArchived { get; private set; }

    private ProductUnit() { }

    internal ProductUnit(Guid productId, Guid unitId, Quantity conversionFactor, string? barcode)
    {
        if (unitId == Guid.Empty)
            throw new ArgumentException("Unit is required.");

        if (conversionFactor.Thousandths <= 0)
            throw new ArgumentException("Invalid conversion factor.");

        Id = Guid.NewGuid();
        ProductId = productId;
        UnitId = unitId;
        ConversionFactor = conversionFactor;
        Barcode = string.IsNullOrWhiteSpace(barcode) ? null : barcode.Trim();
    }

    public void SetBarcode(string? barcode) =>
        Barcode = string.IsNullOrWhiteSpace(barcode) ? null : barcode.Trim();

    /// <summary>PO-46(1): positive factor, up to 3 decimals via Quantity. Changing it never touches old documents - they carry a snapshot.</summary>
    public void SetConversionFactor(Quantity conversionFactor)
    {
        if (conversionFactor.Thousandths <= 0)
            throw new DomainException("معامل التحويل لازم يكون أكبر من صفر.");
        ConversionFactor = conversionFactor;
    }

    public void Archive() => IsArchived = true;
    public void Unarchive() => IsArchived = false;
}
