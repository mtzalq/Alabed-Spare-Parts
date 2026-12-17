using Alabed.Domain.Common;
using Alabed.Domain.Services;

namespace Alabed.Domain.Entities.Invoices;

/// <summary>
/// Sales invoice line (v0.3 section 5.2). Keeps its own copy of price, discount and product
/// name: changing the product card later never changes old invoices (GEN-04).
/// </summary>
public class SalesInvoiceLine
{
    public Guid Id { get; private set; }
    public Guid InvoiceId { get; private set; }
    public int LineNo { get; private set; }
    public Guid ProductId { get; private set; }
    public Guid ProductUnitId { get; private set; }
    public Guid? BatchId { get; private set; }

    /// <summary>GEN-04 snapshot.</summary>
    public string ProductName { get; private set; }

    public Quantity Quantity { get; private set; }

    /// <summary>Quantity in the base unit = Quantity x ConversionFactor, stored for stock and reports.</summary>
    public Quantity BaseQuantity { get; private set; }

    public Money UnitPrice { get; private set; }
    public DiscountKind DiscountKind { get; private set; }
    public long DiscountValue { get; private set; }
    public Money DiscountAmount { get; private set; }

    /// <summary>(Quantity x UnitPrice) - line discount, rounded to the piastre.</summary>
    public Money LineTotal { get; private set; }


    /// <summary>PO-46(4)/GEN-04: unit name and conversion factor as entered; later factor edits never touch old documents. Null only on pre-v31 rows (backfilled by schema step v11).</summary>
    public string? UnitName { get; private set; }
    public Quantity? UnitConversionFactor { get; private set; }

    public void SetUnitSnapshot(string unitName, Quantity conversionFactor)
    {
        UnitName = string.IsNullOrWhiteSpace(unitName) ? null : unitName.Trim();
        UnitConversionFactor = conversionFactor;
    }

    public string? Description { get; private set; }

    private SalesInvoiceLine()
    {
        ProductName = string.Empty;
    }

    internal SalesInvoiceLine(
        Guid invoiceId,
        int lineNo,
        Guid productId,
        Guid productUnitId,
        string productName,
        Quantity quantity,
        Quantity baseQuantity,
        Money unitPrice,
        DiscountKind discountKind,
        long discountValue,
        string? description,
        Guid? batchId)
    {
        var (_, discountAmount, lineTotal) =
            InvoicePricing.ComputeLine(quantity, unitPrice, discountKind, discountValue);

        Id = Guid.NewGuid();
        InvoiceId = invoiceId;
        LineNo = lineNo;
        ProductId = productId;
        ProductUnitId = productUnitId;
        ProductName = productName;
        Quantity = quantity;
        BaseQuantity = baseQuantity;
        UnitPrice = unitPrice;
        DiscountKind = discountKind;
        DiscountValue = discountValue;
        DiscountAmount = discountAmount;
        LineTotal = lineTotal;
        Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        BatchId = batchId;
    }

    internal void SetLineNo(int lineNo) => LineNo = lineNo;

    /// <summary>PO-51 posted edit: a kept line switched to another sellable unit; the caller re-snapshots.</summary>
    internal void ChangeUnit(Guid productUnitId) => ProductUnitId = productUnitId;

    /// <summary>Draft-only edit; the owning invoice enforces its own draft status.</summary>
    internal void Update(
        Quantity quantity,
        Quantity baseQuantity,
        Money unitPrice,
        DiscountKind discountKind,
        long discountValue,
        string? description,
        Guid? batchId)
    {
        if (quantity.IsZero || quantity.IsNegative)
            throw new DomainException("Line quantity must be greater than zero.");

        var (_, discountAmount, lineTotal) =
            InvoicePricing.ComputeLine(quantity, unitPrice, discountKind, discountValue);

        Quantity = quantity;
        BaseQuantity = baseQuantity;
        UnitPrice = unitPrice;
        DiscountKind = discountKind;
        DiscountValue = discountValue;
        DiscountAmount = discountAmount;
        LineTotal = lineTotal;
        Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        BatchId = batchId;
    }
}
