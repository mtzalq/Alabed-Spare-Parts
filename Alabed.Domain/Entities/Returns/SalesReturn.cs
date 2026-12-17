using Alabed.Domain.Common;
using Alabed.Domain.Services;

namespace Alabed.Domain.Entities.Returns;

/// <summary>
/// Sales return (RET-01, v0.3 section 8). Optional link to the original invoice (D-17):
/// linked lines take price and discount from the original line (T-RET-02b) and are capped
/// at sold-minus-previously-returned (RET-02/RET-06); unlinked lines carry a manual price.
/// Reason is mandatory at posting (RET-07). Posted is immutable (PO-20); void reverses (PO-21).
/// </summary>
public class SalesReturn
{
    private readonly List<SalesReturnLine> _lines = [];

    public Guid Id { get; private set; }

    /// <summary>Assigned at posting from the continuous sequence (PO-04); null while draft.</summary>
    public string? Number { get; private set; }

    public DateOnly Date { get; private set; }
    public Guid CustomerId { get; private set; }
    public Guid? WarehouseId { get; private set; }

    /// <summary>Assigns a resolved recorded warehouse only when the return has none.</summary>
    public void AssignDefaultWarehouse(Guid warehouseId)
    {
        if (WarehouseId is not null) return;
        WarehouseId = warehouseId;
    }

    /// <summary>D-17: the original invoice this return is linked to, if any.</summary>
    public Guid? SalesInvoiceId { get; private set; }

    public Money Subtotal { get; private set; }
    public Money Total { get; private set; }

    /// <summary>RET-03/PO-08: chosen at posting - credit on the customer's account or a cash refund voucher.</summary>
    public RefundMethod RefundMethod { get; private set; }

    /// <summary>RET-07: mandatory, free text.</summary>
    public string? Reason { get; private set; }

    /// <summary>RET-03b: the cash-refund disbursement voucher created at posting, when RefundMethod = CashRefund.</summary>
    public Guid? RefundPaymentId { get; private set; }

    public DocumentStatus Status { get; private set; }
    public string? Notes { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? PostedAt { get; private set; }
    public DateTime? VoidedAt { get; private set; }
    public DateOnly? VoidBusinessDate { get; private set; }
    public string? VoidReason { get; private set; }

    public IReadOnlyCollection<SalesReturnLine> Lines => _lines.AsReadOnly();

    private SalesReturn() { }

    public SalesReturn(
        DateOnly date,
        Guid customerId,
        Guid? warehouseId = null,
        Guid? salesInvoiceId = null,
        string? notes = null,
        DateTime? createdAt = null)
    {
        if (customerId == Guid.Empty)
            throw new ArgumentException("Customer is required.", nameof(customerId));

        Id = Guid.NewGuid();
        Date = date;
        CustomerId = customerId;
        WarehouseId = warehouseId;
        SalesInvoiceId = salesInvoiceId;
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

    /// <summary>Unlinked line: manual price (RET-02).</summary>
    public SalesReturnLine AddLine(
        Guid productId,
        Guid productUnitId,
        string productName,
        Quantity quantity,
        Quantity baseQuantity,
        Money unitPrice,
        Guid? batchId = null)
    {
        EnsureDraft("add a line");
        return AddLineInternal(productId, productUnitId, productName, quantity, baseQuantity,
            unitPrice, DiscountKind.None, 0, batchId, sourceInvoiceLineId: null);
    }

    /// <summary>Linked line: price and discount come from the original invoice line (T-RET-02b).</summary>
    public SalesReturnLine AddLinkedLine(
        Guid sourceInvoiceLineId,
        Guid productId,
        Guid productUnitId,
        string productName,
        Quantity quantity,
        Quantity baseQuantity,
        Money unitPrice,
        DiscountKind discountKind,
        long discountValue,
        Guid? batchId = null)
    {
        EnsureDraft("add a line");

        if (SalesInvoiceId is null)
            throw new DomainException("A linked line requires the return to be linked to an invoice.");

        return AddLineInternal(productId, productUnitId, productName, quantity, baseQuantity,
            unitPrice, discountKind, discountValue, batchId, sourceInvoiceLineId);
    }

    private SalesReturnLine AddLineInternal(
        Guid productId, Guid productUnitId, string productName,
        Quantity quantity, Quantity baseQuantity, Money unitPrice,
        DiscountKind discountKind, long discountValue,
        Guid? batchId, Guid? sourceInvoiceLineId)
    {
        if (quantity.IsZero || quantity.IsNegative)
            throw new DomainException("Line quantity must be greater than zero.");

        if (string.IsNullOrWhiteSpace(productName))
            throw new DomainException("Line product name snapshot is required.");

        var line = new SalesReturnLine(
            Id, _lines.Count + 1, productId, productUnitId, productName.Trim(),
            quantity, baseQuantity, unitPrice, discountKind, discountValue, batchId, sourceInvoiceLineId);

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
        // Total nets out the apportioned invoice header discount (v24 PO decision).
        Total = Subtotal - _lines.Aggregate(Money.Zero, (sum, l) => sum + l.InvoiceDiscountShare);
    }

    /// <summary>RET-03/PO-08: refund method is chosen at posting, not before.</summary>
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
    }
}

public enum RefundMethod
{
    /// <summary>Draft: not chosen yet. Posting refuses None (RET-03).</summary>
    None = 0,
    /// <summary>رصيد دائن: the total stays as a credit on the customer's account (T-RET-03a).</summary>
    CreditBalance = 1,
    /// <summary>رد نقدي: a disbursement voucher is created from the treasury (T-RET-03b).</summary>
    CashRefund = 2
}
