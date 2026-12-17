using Alabed.Domain.Common;
using Alabed.Domain.Services;

namespace Alabed.Domain.Entities.Invoices;

/// <summary>
/// Purchase invoice (PUR-01, v0.3 section 5.3). Supplier is required at posting (D-13,
/// T-PUR-01a). OtherCharges (shipping etc.) live on the purchase header only (PO-11) and are
/// kept separate from the goods total (T-PUR-02a). Same lifecycle and PO-20/PO-21 rules as
/// the sales invoice.
/// </summary>
public class PurchaseInvoice
{
    private readonly List<PurchaseInvoiceLine> _lines = [];

    public Guid Id { get; private set; }
    public string? Number { get; private set; }
    public DateOnly Date { get; private set; }

    /// <summary>Time of day of the document: the picked wall-clock time, stored as-is (schema v12). Null on rows predating v12 until backfilled.</summary>
    public TimeOnly? TimeUtc { get; private set; }
    public DateOnly? DueDate { get; private set; }
    public Guid? SupplierId { get; private set; }
    public string? SupplierInvoiceNumber { get; private set; }
    public Guid? WarehouseId { get; private set; }

    /// <summary>Last time a POSTED invoice was edited (stale-editor token for the posted-edit flow); null = never edited.</summary>
    public DateTime? UpdatedAt { get; private set; }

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

    /// <summary>Goods total after discounts. Excludes OtherCharges.</summary>
    public Money Total { get; private set; }

    /// <summary>Extra charges such as shipping (PUR-02), shown separately from the goods total.</summary>
    public Money OtherCharges { get; private set; }

    /// <summary>What the supplier is owed: goods total plus extra charges.</summary>
    public Money GrandTotal => Total + OtherCharges;

    public Money PaidAmount { get; private set; }
    public PaymentStatus PaymentStatus { get; private set; }
    public DocumentStatus Status { get; private set; }
    public string? Notes { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? PostedAt { get; private set; }
    public DateTime? VoidedAt { get; private set; }
    public DateOnly? VoidBusinessDate { get; private set; }
    public string? VoidReason { get; private set; }

    public IReadOnlyCollection<PurchaseInvoiceLine> Lines => _lines.AsReadOnly();

    private PurchaseInvoice() { }

    public PurchaseInvoice(
        DateOnly date,
        Guid? supplierId = null,
        string? supplierInvoiceNumber = null,
        Guid? warehouseId = null,
        DateOnly? dueDate = null,
        string? notes = null,
        DateTime? createdAt = null,
        TimeOnly? timeUtc = null)
    {
        Id = Guid.NewGuid();
        TimeUtc = timeUtc;
        Date = date;
        SupplierId = supplierId;
        SupplierInvoiceNumber = string.IsNullOrWhiteSpace(supplierInvoiceNumber)
            ? null : supplierInvoiceNumber.Trim();
        WarehouseId = warehouseId;
        DueDate = dueDate;
        Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        Status = DocumentStatus.Draft;
        PaymentStatus = PaymentStatus.Unpaid;
        Subtotal = Money.Zero;
        DiscountAmount = Money.Zero;
        Total = Money.Zero;
        OtherCharges = Money.Zero;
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

    public PurchaseInvoiceLine AddLine(
        Guid productId,
        Guid productUnitId,
        string productName,
        Quantity quantity,
        Quantity baseQuantity,
        Money unitCost,
        DiscountKind discountKind = DiscountKind.None,
        long discountValue = 0,
        string? description = null,
        string? batchNo = null,
        DateOnly? expiryDate = null)
    {
        EnsureDraft("add a line");

        if (quantity.IsZero || quantity.IsNegative)
            throw new DomainException("Line quantity must be greater than zero.");

        if (string.IsNullOrWhiteSpace(productName))
            throw new DomainException("Line product name snapshot is required.");

        var line = new PurchaseInvoiceLine(
            Id, _lines.Count + 1, productId, productUnitId, productName.Trim(),
            quantity, baseQuantity, unitCost, discountKind, discountValue, description,
            batchNo, expiryDate);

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

    public void SetDiscount(DiscountKind kind, long value)
    {
        EnsureDraft("change the discount");
        DiscountKind = kind;
        DiscountValue = value;
        RecalculateTotals();
    }

    public void SetOtherCharges(Money charges)
    {
        EnsureDraft("change extra charges");
        if (charges.IsNegative)
            throw new DomainException("Extra charges cannot be negative.");
        OtherCharges = charges;
    }

    public void SetSupplier(Guid supplierId)
    {
        EnsureDraft("change the supplier");
        if (supplierId == Guid.Empty)
            throw new DomainException("Supplier is required.");
        SupplierId = supplierId;
    }

    public void SetNotes(string? notes)
    {
        EnsureDraft("change notes");
        Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
    }

    /// <summary>Draft-only wholesale header edit (A2: a saved draft reopens editable).</summary>
    public void SetHeader(
        DateOnly date,
        Guid supplierId,
        string? supplierInvoiceNumber,
        Guid? warehouseId,
        DateOnly? dueDate,
        string? notes,
        TimeOnly? timeUtc = null)
    {
        EnsureDraft("edit the invoice");
        if (supplierId == Guid.Empty)
            throw new DomainException("Supplier is required.");
        Date = date;
        TimeUtc = timeUtc ?? TimeUtc;
        SupplierId = supplierId;
        SupplierInvoiceNumber = string.IsNullOrWhiteSpace(supplierInvoiceNumber) ? null : supplierInvoiceNumber.Trim();
        WarehouseId = warehouseId;
        DueDate = dueDate;
        Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
    }

    // ---- posted edit (engine-only; callers validated stock and cost basis first) ----
    private void EnsurePostedForEdit()
    {
        if (Status != DocumentStatus.Posted)
            throw new DomainException("التعديل على الفواتير المرحلة بس.");
    }

    public void EditPostedHeader(DateOnly date, TimeOnly? timeUtc, Guid supplierId, string? supplierInvoiceNumber, DateOnly? dueDate, string? notes)
    {
        EnsurePostedForEdit();
        if (supplierId == Guid.Empty) throw new DomainException("Supplier is required.");
        Date = date;
        TimeUtc = timeUtc ?? TimeUtc;
        SupplierId = supplierId;
        SupplierInvoiceNumber = string.IsNullOrWhiteSpace(supplierInvoiceNumber) ? null : supplierInvoiceNumber.Trim();
        DueDate = dueDate;
        Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
    }

    public PurchaseInvoiceLine AddPostedLine(Guid productId, Guid productUnitId, string productName, Quantity quantity, Quantity baseQuantity,
        Money unitCost, DiscountKind discountKind, long discountValue, string? description, string? batchNo, DateOnly? expiryDate)
    {
        EnsurePostedForEdit();
        if (quantity.IsZero || quantity.IsNegative) throw new DomainException("Line quantity must be greater than zero.");
        var line = new PurchaseInvoiceLine(Id, _lines.Count + 1, productId, productUnitId, productName.Trim(), quantity, baseQuantity,
            unitCost, discountKind, discountValue, description, batchNo, expiryDate);
        _lines.Add(line);
        RecalculateTotals();
        return line;
    }

    public void EditPostedLineQuantity(Guid lineId, Quantity quantity, Quantity baseQuantity, string? description)
    {
        EnsurePostedForEdit();
        var line = _lines.FirstOrDefault(l => l.Id == lineId) ?? throw new DomainException("Line not found.");
        line.ApplyPostedQuantity(quantity, baseQuantity, description);
        RecalculateTotals();
    }

    public void SetPostedDiscount(DiscountKind kind, long value)
    {
        EnsurePostedForEdit();
        DiscountKind = kind;
        DiscountValue = value;
        RecalculateTotals();
    }

    public void SetPostedOtherCharges(Money charges)
    {
        EnsurePostedForEdit();
        if (charges.IsNegative) throw new DomainException("Extra charges cannot be negative.");
        OtherCharges = charges;
    }

    public void MarkEdited(DateTime at) => UpdatedAt = at;

    public void RecalculateTotals()
    {
        Subtotal = _lines.Aggregate(Money.Zero, (sum, l) => sum + l.LineTotal);
        DiscountAmount = InvoicePricing.ComputeDiscount(Subtotal, DiscountKind, DiscountValue);
        Total = Subtotal - DiscountAmount;
    }

    public void Post(string number, DateTime postedAt)
    {
        if (Status != DocumentStatus.Draft)
            throw new DomainException("Only a draft invoice can be posted.");

        if (SupplierId is null)
            throw new DomainException("A purchase invoice cannot be posted without a supplier.");

        if (_lines.Count == 0)
            throw new DomainException("Cannot post an invoice without lines.");

        if (string.IsNullOrWhiteSpace(number))
            throw new DomainException("A posted invoice requires a number.");

        Number = number;
        Status = DocumentStatus.Posted;
        PostedAt = postedAt;
    }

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

    /// <summary>PO-20: written only by the payment/posting engine.</summary>
    public void ApplyPaymentState(Money paidAmount)
    {
        if (Status == DocumentStatus.Draft)
            throw new DomainException("A draft invoice cannot receive payments.");

        if (paidAmount.IsNegative || paidAmount > GrandTotal)
            throw new DomainException("Paid amount must be between zero and the amount owed.");

        PaidAmount = paidAmount;
        PaymentStatus = paidAmount.IsZero
            ? PaymentStatus.Unpaid
            : paidAmount < GrandTotal
                ? PaymentStatus.PartiallyPaid
                : PaymentStatus.Paid;
    }
}
