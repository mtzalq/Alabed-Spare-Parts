using Alabed.Domain.Common;
using Alabed.Domain.Services;

namespace Alabed.Domain.Entities.Invoices;

/// <summary>
/// Sales invoice (SAL-01, v0.3 section 5.1). Draft is freely editable; Posted is locked
/// except the PO-20 allowed columns (Status/VoidedAt/VoidReason via Void, PaidAmount/
/// PaymentStatus via the payment engine); Voided keeps the document visible with its reason.
/// Customer is optional to allow a cash-sale invoice (D-13).
/// </summary>
public class SalesInvoice
{
    private readonly List<SalesInvoiceLine> _lines = [];

    public Guid Id { get; private set; }

    /// <summary>Assigned at posting from the continuous sequence (PO-04); null while draft.</summary>
    public string? Number { get; private set; }

    public DateOnly Date { get; private set; }

    /// <summary>Time of day of the document: the picked wall-clock time, stored as-is (schema v12). Null on rows predating v12 until backfilled.</summary>
    public TimeOnly? TimeUtc { get; private set; }
    public DateOnly? DueDate { get; private set; }
    public Guid? CustomerId { get; private set; }
    public Guid? PriceListId { get; private set; }
    public Guid? WarehouseId { get; private set; }

    /// <summary>A draft saved without a warehouse is posted into the default warehouse (stock tracking is always on).</summary>
    public void AssignDefaultWarehouse(Guid warehouseId)
    {
        if (WarehouseId is not null) return;
        WarehouseId = warehouseId;
    }

    public Money Subtotal { get; private set; }
    public DiscountKind DiscountKind { get; private set; }
    public long DiscountValue { get; private set; }
    public Money DiscountAmount { get; private set; }
    public Money Total { get; private set; }

    /// <summary>Written only by the payment engine or the posting engine (PO-20).</summary>
    public Money PaidAmount { get; private set; }

    public PaymentStatus PaymentStatus { get; private set; }
    public DocumentStatus Status { get; private set; }
    public string? Notes { get; private set; }

    /// <summary>PO-14/DEF-44: cash received on a cash sale is stored; the change is always derived, never stored.</summary>
    public Money? ReceivedAmount { get; private set; }

    /// <summary>Change due = ReceivedAmount - Total; null when nothing was received or received < total (T-SAL-09b: never negative, the rest stays on the customer's account for credit sales).</summary>
    public Money? ChangeGiven =>
        ReceivedAmount is null || ReceivedAmount.Value < Total ? null : ReceivedAmount.Value - Total;

    public DateTime CreatedAt { get; private set; }
    public DateTime? PostedAt { get; private set; }

    /// <summary>PO-51: stamp of the last posted edit. The editor sends back the stamp it saw;
    /// a mismatch refuses the edit ("الفاتورة اتغيرت، افتحها تاني"). Null until the first edit.</summary>
    public DateTime? UpdatedAt { get; private set; }
    public DateTime? VoidedAt { get; private set; }
    public DateOnly? VoidBusinessDate { get; private set; }
    public string? VoidReason { get; private set; }

    public IReadOnlyCollection<SalesInvoiceLine> Lines => _lines.AsReadOnly();

    private SalesInvoice() { }

    public SalesInvoice(
        DateOnly date,
        Guid? customerId = null,
        Guid? priceListId = null,
        Guid? warehouseId = null,
        DateOnly? dueDate = null,
        string? notes = null,
        DateTime? createdAt = null,
        TimeOnly? timeUtc = null)
    {
        Id = Guid.NewGuid();
        Date = date;
        TimeUtc = timeUtc;
        CustomerId = customerId;
        PriceListId = priceListId;
        WarehouseId = warehouseId;
        DueDate = dueDate;
        Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        Status = DocumentStatus.Draft;
        PaymentStatus = PaymentStatus.Unpaid;
        Subtotal = Money.Zero;
        DiscountAmount = Money.Zero;
        Total = Money.Zero;
        PaidAmount = Money.Zero;
        DiscountKind = DiscountKind.None;
        CreatedAt = createdAt ?? DateTime.UtcNow;
    }

    private void EnsureDraft(string action)
    {
        if (Status != DocumentStatus.Draft)
            throw new DomainException(
                $"Cannot {action} unless the invoice is a draft. " +
                "Posted invoices change only by void/reverse-and-repost (PO-20, PO-21).");
    }

    public SalesInvoiceLine AddLine(
        Guid productId,
        Guid productUnitId,
        string productName,
        Quantity quantity,
        Quantity baseQuantity,
        Money unitPrice,
        DiscountKind discountKind = DiscountKind.None,
        long discountValue = 0,
        string? description = null,
        Guid? batchId = null)
    {
        EnsureDraft("add a line");
        return AddLineCore(productId, productUnitId, productName, quantity, baseQuantity,
            unitPrice, discountKind, discountValue, description, batchId);
    }

    // ---- PO-51 diff-based posted edit: the service's edit engine calls these, posted only ----

    private void EnsurePostedForEdit()
    {
        if (Status != DocumentStatus.Posted)
            throw new DomainException("التعديل على الفواتير المرحلة بس. المسودات تتعدل من شاشة المسودات.");
    }

    /// <summary>Adds a line to a POSTED invoice (the edit engine already validated stock and costs).</summary>
    public SalesInvoiceLine AddPostedLine(
        Guid productId,
        Guid productUnitId,
        string productName,
        Quantity quantity,
        Quantity baseQuantity,
        Money unitPrice,
        DiscountKind discountKind = DiscountKind.None,
        long discountValue = 0,
        string? description = null,
        Guid? batchId = null)
    {
        EnsurePostedForEdit();
        return AddLineCore(productId, productUnitId, productName, quantity, baseQuantity,
            unitPrice, discountKind, discountValue, description, batchId);
    }

    private SalesInvoiceLine AddLineCore(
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
        if (quantity.IsZero || quantity.IsNegative)
            throw new DomainException("Line quantity must be greater than zero.");

        if (string.IsNullOrWhiteSpace(productName))
            throw new DomainException("Line product name snapshot is required.");

        var line = new SalesInvoiceLine(
            Id, _lines.Count + 1, productId, productUnitId, productName.Trim(),
            quantity, baseQuantity, unitPrice, discountKind, discountValue, description, batchId);

        _lines.Add(line);
        RecalculateTotals();
        return line;
    }

    /// <summary>Removes a line from a POSTED invoice (edit engine).</summary>
    public void RemovePostedLine(Guid lineId)
    {
        EnsurePostedForEdit();
        var line = _lines.FirstOrDefault(l => l.Id == lineId)
            ?? throw new DomainException("Line not found.");
        _lines.Remove(line);
        for (var i = 0; i < _lines.Count; i++)
            _lines[i].SetLineNo(i + 1);
        RecalculateTotals();
    }

    /// <summary>Applies the edited values to a kept line of a POSTED invoice (edit engine).</summary>
    public void EditPostedLine(
        Guid lineId,
        Guid productUnitId,
        Quantity quantity,
        Quantity baseQuantity,
        Money unitPrice,
        DiscountKind discountKind,
        long discountValue,
        string? description,
        Guid? batchId,
        string? unitName,
        Quantity? unitConversionFactor)
    {
        EnsurePostedForEdit();
        var line = _lines.FirstOrDefault(l => l.Id == lineId)
            ?? throw new DomainException("Line not found.");
        line.Update(quantity, baseQuantity, unitPrice, discountKind, discountValue, description, batchId);
        if (productUnitId != line.ProductUnitId)
        {
            line.ChangeUnit(productUnitId);
            if (unitName is not null && unitConversionFactor is not null)
                line.SetUnitSnapshot(unitName, unitConversionFactor.Value);
        }
        RecalculateTotals();
    }

    /// <summary>Header edit on a POSTED invoice (edit engine). Number and PostedAt never change.</summary>
    public void EditPostedHeader(
        DateOnly date,
        TimeOnly? timeUtc,
        Guid? customerId,
        Guid? priceListId,
        Guid? warehouseId,
        DateOnly? dueDate,
        string? notes)
    {
        EnsurePostedForEdit();
        Date = date;
        TimeUtc = timeUtc ?? TimeUtc;
        CustomerId = customerId;
        PriceListId = priceListId;
        WarehouseId = warehouseId;
        DueDate = dueDate;
        Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
    }

    /// <summary>Header discount edit on a POSTED invoice (edit engine; refused by the service when returns exist).</summary>
    public void SetPostedDiscount(DiscountKind kind, long value)
    {
        EnsurePostedForEdit();
        DiscountKind = kind;
        DiscountValue = value;
        RecalculateTotals();
    }

    /// <summary>Stamps the edit instant for the stale-editor check.</summary>
    public void MarkEdited(DateTime at) => UpdatedAt = at;

    /// <summary>
    /// SAL-16: scanning an item already on the draft merges into that line instead of
    /// adding a duplicate row. Merges only when the existing line is identical in product,
    /// unit, price, and carries no discount, batch or note - a discounted or
    /// batch-specific line never absorbs scans.
    /// </summary>
    public SalesInvoiceLine AddOrIncrementLine(
        Guid productId,
        Guid productUnitId,
        string productName,
        Quantity quantity,
        Quantity baseQuantity,
        Money unitPrice,
        DiscountKind discountKind = DiscountKind.None,
        long discountValue = 0,
        string? description = null,
        Guid? batchId = null)
    {
        if (discountKind == DiscountKind.None && discountValue == 0
            && batchId is null && string.IsNullOrWhiteSpace(description))
        {
            var existing = _lines.FirstOrDefault(l =>
                l.ProductId == productId && l.ProductUnitId == productUnitId
                && l.UnitPrice.Piastres == unitPrice.Piastres
                && l.DiscountKind == DiscountKind.None && l.DiscountValue == 0
                && l.BatchId is null && l.Description is null);

            if (existing is not null)
            {
                EnsureDraft("merge a scanned line");
                existing.Update(
                    existing.Quantity + quantity, existing.BaseQuantity + baseQuantity,
                    unitPrice, DiscountKind.None, 0, null, null);
                RecalculateTotals();
                return existing;
            }
        }

        return AddLine(productId, productUnitId, productName, quantity, baseQuantity,
            unitPrice, discountKind, discountValue, description, batchId);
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

    public void SetDiscount(DiscountKind kind, long value)
    {
        EnsureDraft("change the discount");
        DiscountKind = kind;
        DiscountValue = value;
        RecalculateTotals();
    }

    public void SetReceivedAmount(Money? receivedAmount)
    {
        EnsureDraft("set cash received");

        if (receivedAmount is not null && receivedAmount.Value.IsNegative)
            throw new DomainException("Cash received cannot be negative.");

        ReceivedAmount = receivedAmount;
    }

    public void SetNotes(string? notes)
    {
        EnsureDraft("change notes");
        Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
    }

    /// <summary>Draft-only wholesale header edit (A2: a saved draft reopens editable).</summary>
    public void SetHeader(
        DateOnly date,
        Guid? customerId,
        Guid? priceListId,
        Guid? warehouseId,
        DateOnly? dueDate,
        string? notes,
        TimeOnly? timeUtc = null)
    {
        EnsureDraft("edit the invoice");
        Date = date;
        TimeUtc = timeUtc ?? TimeUtc;
        CustomerId = customerId;
        PriceListId = priceListId;
        WarehouseId = warehouseId;
        DueDate = dueDate;
        Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
    }

    public void RecalculateTotals()
    {
        Subtotal = _lines.Aggregate(Money.Zero, (sum, l) => sum + l.LineTotal);
        DiscountAmount = InvoicePricing.ComputeDiscount(Subtotal, DiscountKind, DiscountValue);
        Total = Subtotal - DiscountAmount;
    }

    /// <summary>Posts the invoice with its newly allocated number (PO-04). No stock/financial side effects here; the application posting engine applies those in the same transaction.</summary>
    public void Post(string number, DateTime postedAt)
    {
        if (Status != DocumentStatus.Draft)
            throw new DomainException("Only a draft invoice can be posted.");

        if (_lines.Count == 0)
            throw new DomainException("Cannot post an invoice without lines.");

        if (string.IsNullOrWhiteSpace(number))
            throw new DomainException("A posted invoice requires a number.");

        Number = number;
        Status = DocumentStatus.Posted;
        PostedAt = postedAt;
    }

    /// <summary>Voids a posted invoice (GEN-02, PO-21): reason required, document stays visible. The posting engine appends reverse movements dated the void day.</summary>
    public void Void(string reason, DateTime voidedAt, DateOnly? businessDate = null)
    {
        if (Status == DocumentStatus.Voided)
            throw new DomainException("The invoice is already voided.");

        if (Status != DocumentStatus.Posted)
            throw new DomainException("Only a posted invoice can be voided.");

        if (string.IsNullOrWhiteSpace(reason))
            throw new DomainException("Void reason is required.");

        Status = DocumentStatus.Voided;
        VoidedAt = voidedAt;
        VoidBusinessDate = businessDate;
        VoidReason = reason.Trim();
    }

    /// <summary>PO-20: PaidAmount and PaymentStatus are written ONLY by the payment/posting engine, never by the user.</summary>
    public void ApplyPaymentState(Money paidAmount, DateTime? at = null)
    {
        if (Status == DocumentStatus.Draft)
            throw new DomainException("A draft invoice cannot receive payments.");

        if (paidAmount.IsNegative || paidAmount > Total)
            throw new DomainException("Paid amount must be between zero and the invoice total.");

        PaidAmount = paidAmount;
        PaymentStatus = paidAmount.IsZero
            ? PaymentStatus.Unpaid
            : paidAmount < Total
                ? PaymentStatus.PartiallyPaid
                : PaymentStatus.Paid;
    }
}
