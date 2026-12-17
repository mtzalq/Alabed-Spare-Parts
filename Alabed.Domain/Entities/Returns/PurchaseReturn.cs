using Alabed.Domain.Common;
using Alabed.Domain.Services;

namespace Alabed.Domain.Entities.Returns;

/// <summary>
/// Purchase return (RET-01, v0.3 section 8). Mirrors the sales return against a supplier:
/// optional link to the original purchase invoice (D-17), linked lines take the original
/// cost, stock leaves the warehouse (RET-04), reason mandatory at posting (RET-07).
/// Settlement at posting: credit on the supplier's account or a cash-refund receipt voucher.
/// </summary>
public class PurchaseReturn
{
    private readonly List<PurchaseReturnLine> _lines = [];

    public Guid Id { get; private set; }

    /// <summary>Assigned at posting from the continuous sequence (PO-04); null while draft.</summary>
    public string? Number { get; private set; }

    public DateOnly Date { get; private set; }
    public Guid SupplierId { get; private set; }
    public Guid? WarehouseId { get; private set; }

    /// <summary>Assigns a resolved recorded warehouse only when the return has none.</summary>
    public void AssignDefaultWarehouse(Guid warehouseId)
    {
        if (WarehouseId is not null) return;
        WarehouseId = warehouseId;
    }

    /// <summary>D-17: the original purchase invoice this return is linked to, if any.</summary>
    public Guid? PurchaseInvoiceId { get; private set; }

    public Money Subtotal { get; private set; }
    public Money Total { get; private set; }

    /// <summary>RET-03/PO-08: chosen at posting - credit on the supplier's account or cash back.</summary>
    public RefundMethod RefundMethod { get; private set; }

    /// <summary>RET-07: mandatory, free text.</summary>
    public string? Reason { get; private set; }

    /// <summary>The cash-refund receipt voucher created at posting, when RefundMethod = CashRefund.</summary>
    public Guid? RefundPaymentId { get; private set; }

    /// <summary>
    /// PO-60: supplier credit minus the stock value actually removed, on lines where the linked-return clamp
    /// bound (pool value was below the receipt-attributed value). Zero otherwise. Stored at posting.
    /// </summary>
    public Money ValuationVariance { get; private set; }

    public void RecordValuationVariance(Money variance)
    {
        if (Status != DocumentStatus.Posted)
            throw new DomainException("Valuation variance is recorded at posting.");
        ValuationVariance = variance;
    }

    public DocumentStatus Status { get; private set; }
    public string? Notes { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? PostedAt { get; private set; }
    public DateTime? VoidedAt { get; private set; }
    public DateOnly? VoidBusinessDate { get; private set; }
    public string? VoidReason { get; private set; }

    public IReadOnlyCollection<PurchaseReturnLine> Lines => _lines.AsReadOnly();

    private PurchaseReturn() { }

    public PurchaseReturn(
        DateOnly date,
        Guid supplierId,
        Guid? warehouseId = null,
        Guid? purchaseInvoiceId = null,
        string? notes = null,
        DateTime? createdAt = null)
    {
        if (supplierId == Guid.Empty)
            throw new ArgumentException("Supplier is required.", nameof(supplierId));

        Id = Guid.NewGuid();
        Date = date;
        SupplierId = supplierId;
        WarehouseId = warehouseId;
        PurchaseInvoiceId = purchaseInvoiceId;
        Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        Status = DocumentStatus.Draft;
        RefundMethod = RefundMethod.None;
        Subtotal = Money.Zero;
        Total = Money.Zero;
        CreatedAt = createdAt ?? DateTime.UtcNow;
    }

    private void EnsureDraft(string action)
    {
        if (Status != DocumentStatus.Draft)
            throw new DomainException(
                $"Cannot {action} unless the return is a draft. Posted returns change only by void (PO-20, PO-21).");
    }

    /// <summary>Unlinked line: manual cost (RET-02).</summary>
    public PurchaseReturnLine AddLine(
        Guid productId,
        Guid productUnitId,
        string productName,
        Quantity quantity,
        Quantity baseQuantity,
        Money unitCost,
        Guid? batchId = null)
    {
        EnsureDraft("add a line");
        return AddLineInternal(productId, productUnitId, productName, quantity, baseQuantity,
            unitCost, DiscountKind.None, 0, batchId, sourceInvoiceLineId: null);
    }

    /// <summary>Linked line: cost and discount come from the original invoice line (T-RET-02b).</summary>
    public PurchaseReturnLine AddLinkedLine(
        Guid sourceInvoiceLineId,
        Guid productId,
        Guid productUnitId,
        string productName,
        Quantity quantity,
        Quantity baseQuantity,
        Money unitCost,
        DiscountKind discountKind,
        long discountValue,
        Guid? batchId = null)
    {
        EnsureDraft("add a line");

        if (PurchaseInvoiceId is null)
            throw new DomainException("A linked line requires the return to be linked to an invoice.");

        return AddLineInternal(productId, productUnitId, productName, quantity, baseQuantity,
            unitCost, discountKind, discountValue, batchId, sourceInvoiceLineId);
    }

    private PurchaseReturnLine AddLineInternal(
        Guid productId, Guid productUnitId, string productName,
        Quantity quantity, Quantity baseQuantity, Money unitCost,
        DiscountKind discountKind, long discountValue,
        Guid? batchId, Guid? sourceInvoiceLineId)
    {
        if (quantity.IsZero || quantity.IsNegative)
            throw new DomainException("Line quantity must be greater than zero.");

        if (string.IsNullOrWhiteSpace(productName))
            throw new DomainException("Line product name snapshot is required.");

        var line = new PurchaseReturnLine(
            Id, _lines.Count + 1, productId, productUnitId, productName.Trim(),
            quantity, baseQuantity, unitCost, discountKind, discountValue, batchId, sourceInvoiceLineId);

        _lines.Add(line);
        RecalculateTotals();
        return line;
    }

    public void RemoveLine(Guid lineId)
    {
        EnsureDraft("remove a line");
        var line = _lines.FirstOrDefault(l => l.Id == lineId)
            ?? throw new DomainException("Line not found.");
        _lines.Remove(line);
        for (var i = 0; i < _lines.Count; i++)
            _lines[i].SetLineNo(i + 1);
        RecalculateTotals();
    }

    public void RecalculateTotals()
    {
        Subtotal = _lines.Aggregate(Money.Zero, (sum, l) => sum + l.LineTotal);
        // Total nets out the apportioned invoice header discount (v25 PO decision, mirror of sales).
        Total = Subtotal - _lines.Aggregate(Money.Zero, (sum, l) => sum + l.InvoiceDiscountShare);
    }

    public void Post(string number, RefundMethod refundMethod, string reason, DateTime postedAt)
    {
        EnsureDraft("post");

        if (_lines.Count == 0)
            throw new DomainException("Cannot post an empty return.");

        if (refundMethod == RefundMethod.None)
            throw new DomainException("Choose how to settle the return: credit balance or cash refund.");

        if (string.IsNullOrWhiteSpace(reason))
            throw new DomainException("سبب المرتجع مطلوب.");

        Number = number;
        RefundMethod = refundMethod;
        Reason = reason.Trim();
        Status = DocumentStatus.Posted;
        PostedAt = postedAt;
    }

    public void SetRefundPayment(Guid paymentId)
    {
        if (Status != DocumentStatus.Posted)
            throw new DomainException("Refund payment is recorded at posting.");
        RefundPaymentId = paymentId;
    }

    public void Void(string reason, DateTime voidedAt, DateOnly? businessDate = null)
    {
        if (Status == DocumentStatus.Voided)
            throw new DomainException("The return is already voided.");

        if (Status != DocumentStatus.Posted)
            throw new DomainException("Only a posted return can be voided.");

        if (string.IsNullOrWhiteSpace(reason))
            throw new DomainException("Void reason is required.");

        Status = DocumentStatus.Voided;
        VoidedAt = voidedAt;
        VoidBusinessDate = businessDate;
        VoidReason = reason.Trim();
        // PO-61: ValuationVariance stays on the voided document as audit history; reports exclude voided returns.
    }
}
