using Alabed.Domain.Common;
using Alabed.Domain.Services;

namespace Alabed.Domain.Entities.Invoices;

/// <summary>
/// Purchase invoice line with unit cost (v0.3 section 5.3). For expiry-tracked products the
/// line carries the batch number and expiry; posting creates or updates the StockBatch and
/// stamps BatchId.
/// </summary>
public class PurchaseInvoiceLine
{
    public Guid Id { get; private set; }
    public Guid InvoiceId { get; private set; }
    public int LineNo { get; private set; }
    public Guid ProductId { get; private set; }
    public Guid ProductUnitId { get; private set; }

    /// <summary>GEN-04 snapshot.</summary>
    public string ProductName { get; private set; }

    public Quantity Quantity { get; private set; }
    public Quantity BaseQuantity { get; private set; }
    public Money UnitCost { get; private set; }
    public DiscountKind DiscountKind { get; private set; }
    public long DiscountValue { get; private set; }
    public Money DiscountAmount { get; private set; }
    public Money LineTotal { get; private set; }
    public string? Description { get; private set; }

    /// <summary>Batch data for tracked products (PO-01); BatchId is assigned at posting.</summary>
    public string? BatchNo { get; private set; }
    public DateOnly? ExpiryDate { get; private set; }
    public Guid? BatchId { get; private set; }


    /// <summary>PO-46(4)/GEN-04: unit name and conversion factor as entered; later factor edits never touch old documents. Null only on pre-v31 rows (backfilled by schema step v11).</summary>
    public string? UnitName { get; private set; }
    public Quantity? UnitConversionFactor { get; private set; }

    public void SetUnitSnapshot(string unitName, Quantity conversionFactor)
    {
        UnitName = string.IsNullOrWhiteSpace(unitName) ? null : unitName.Trim();
        UnitConversionFactor = conversionFactor;
    }

    private PurchaseInvoiceLine()
    {
        ProductName = string.Empty;
    }

    internal PurchaseInvoiceLine(
        Guid invoiceId,
        int lineNo,
        Guid productId,
        Guid productUnitId,
        string productName,
        Quantity quantity,
        Quantity baseQuantity,
        Money unitCost,
        DiscountKind discountKind,
        long discountValue,
        string? description,
        string? batchNo,
        DateOnly? expiryDate)
    {
        var (_, discountAmount, lineTotal) =
            InvoicePricing.ComputeLine(quantity, unitCost, discountKind, discountValue);

        Id = Guid.NewGuid();
        InvoiceId = invoiceId;
        LineNo = lineNo;
        ProductId = productId;
        ProductUnitId = productUnitId;
        ProductName = productName;
        Quantity = quantity;
        BaseQuantity = baseQuantity;
        UnitCost = unitCost;
        DiscountKind = discountKind;
        DiscountValue = discountValue;
        DiscountAmount = discountAmount;
        LineTotal = lineTotal;
        Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        BatchNo = string.IsNullOrWhiteSpace(batchNo) ? null : batchNo.Trim();
        ExpiryDate = expiryDate;
    }

    internal void SetLineNo(int lineNo) => LineNo = lineNo;

    /// <summary>Posted edit: quantity (and note) change with the SAME unit cost, discount kind and value; recomputes the line total.</summary>
    internal void ApplyPostedQuantity(Quantity quantity, Quantity baseQuantity, string? description)
    {
        if (quantity.IsZero || quantity.IsNegative) throw new DomainException("Line quantity must be greater than zero.");
        var (_, discountAmount, lineTotal) = InvoicePricing.ComputeLine(quantity, UnitCost, DiscountKind, DiscountValue);
        Quantity = quantity;
        BaseQuantity = baseQuantity;
        DiscountAmount = discountAmount;
        LineTotal = lineTotal;
        Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
    }

    /// <summary>Posting engine links the resolved batch.</summary>
    public void AssignBatch(Guid batchId)
    {
        if (batchId == Guid.Empty)
            throw new DomainException("Batch is required.");
        BatchId = batchId;
    }
}
