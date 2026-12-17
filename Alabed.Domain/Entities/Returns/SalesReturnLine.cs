using Alabed.Domain.Common;
using Alabed.Domain.Services;

namespace Alabed.Domain.Entities.Returns;

/// <summary>
/// Sales return line (RET-01). Price/discount are snapshots: from the original line when
/// linked (T-RET-02b), manual when unlinked (RET-02). Batch identifies the returning batch
/// for tracked items (BAT-06).
/// </summary>
public class SalesReturnLine
{
    public Guid Id { get; private set; }
    public Guid ReturnId { get; private set; }
    public int LineNo { get; private set; }
    public Guid ProductId { get; private set; }
    public Guid ProductUnitId { get; private set; }
    public Guid? BatchId { get; private set; }

    /// <summary>D-17: the original invoice line, when linked. Drives the RET-06 remaining-quantity cap.</summary>
    public Guid? SourceInvoiceLineId { get; private set; }

    /// <summary>GEN-04 snapshot.</summary>
    public string ProductName { get; private set; }

    public Quantity Quantity { get; private set; }
    public Quantity BaseQuantity { get; private set; }
    public Money UnitPrice { get; private set; }
    public DiscountKind DiscountKind { get; private set; }
    public long DiscountValue { get; private set; }
    public Money DiscountAmount { get; private set; }
    public Money LineTotal { get; private set; }

    /// <summary>
    /// PO decision (v24): the share of the source invoice's HEADER discount apportioned to the
    /// returned quantity - the customer is never credited more than he actually paid for these
    /// units. Zero for unlinked lines; computed cumulatively at posting so partial returns sum
    /// exactly (a full return credits the invoice net).
    /// </summary>
    public Money InvoiceDiscountShare { get; private set; } = Money.Zero;


    /// <summary>PO-46(4)/GEN-04: unit name and conversion factor as entered; later factor edits never touch old documents. Null only on pre-v31 rows (backfilled by schema step v11).</summary>
    public string? UnitName { get; private set; }
    public Quantity? UnitConversionFactor { get; private set; }

    public void SetUnitSnapshot(string unitName, Quantity conversionFactor)
    {
        UnitName = string.IsNullOrWhiteSpace(unitName) ? null : unitName.Trim();
        UnitConversionFactor = conversionFactor;
    }

    private SalesReturnLine()
    {
        ProductName = string.Empty;
    }

    internal SalesReturnLine(
        Guid returnId,
        int lineNo,
        Guid productId,
        Guid productUnitId,
        string productName,
        Quantity quantity,
        Quantity baseQuantity,
        Money unitPrice,
        DiscountKind discountKind,
        long discountValue,
        Guid? batchId,
        Guid? sourceInvoiceLineId)
    {
        var (_, discountAmount, lineTotal) =
            InvoicePricing.ComputeLine(quantity, unitPrice, discountKind, discountValue);

        Id = Guid.NewGuid();
        ReturnId = returnId;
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
        BatchId = batchId;
        SourceInvoiceLineId = sourceInvoiceLineId;
    }

    internal void SetLineNo(int lineNo) => LineNo = lineNo;

    /// <summary>Set by SalesReturnService when (re)apportioning the source invoice's header discount.</summary>
    public void SetInvoiceDiscountShare(Money share) => InvoiceDiscountShare = share;
}
