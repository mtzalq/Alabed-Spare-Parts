using Alabed.Domain.Common;

namespace Alabed.Domain.Entities.Stock;

/// <summary>
/// INV-07: a transfer of stock between two warehouses. Posting writes a TransferOut movement
/// on the source and a TransferIn on the destination, valued at the source's running average
/// cost (INV-02: balances stay the sum of movements). A posted transfer is never edited;
/// a mistake is corrected with a transfer back.
/// </summary>
public class StockTransfer
{
    private readonly List<StockTransferLine> _lines = [];

    public Guid Id { get; private set; }
    public string? Number { get; private set; }
    public DateOnly Date { get; private set; }
    public Guid FromWarehouseId { get; private set; }
    public Guid ToWarehouseId { get; private set; }
    public string? Notes { get; private set; }
    public DateTime CreatedAt { get; private set; }
    /// <summary>10.2: a posted transfer can be voided instead of corrected with a transfer back (which re-prices).</summary>
    public bool IsVoided { get; private set; }
    public string? VoidReason { get; private set; }
    public DateTime? VoidedAt { get; private set; }

    public IReadOnlyCollection<StockTransferLine> Lines => _lines.AsReadOnly();

    private StockTransfer() { }

    public StockTransfer(DateOnly date, Guid fromWarehouseId, Guid toWarehouseId, string? notes, DateTime createdAt)
    {
        if (fromWarehouseId == Guid.Empty || toWarehouseId == Guid.Empty)
            throw new ArgumentException("Both warehouses are required.");
        if (fromWarehouseId == toWarehouseId)
            throw new DomainException("لا يمكن التحويل من المخزن إلى نفسه.");

        Id = Guid.NewGuid();
        Date = date;
        FromWarehouseId = fromWarehouseId;
        ToWarehouseId = toWarehouseId;
        Notes = notes;
        CreatedAt = createdAt;
    }

    public void SetNumber(string number) => Number = number;

    /// <summary>10.2: voids the transfer. Both legs are reversed by the service at their original cost.</summary>
    public void Void(string reason, DateTime voidedAt)
    {
        if (IsVoided)
            throw new DomainException("التحويل ده ملغي بالفعل.");
        if (string.IsNullOrWhiteSpace(reason))
            throw new DomainException("سبب الإلغاء مطلوب.");
        IsVoided = true;
        VoidReason = reason.Trim();
        VoidedAt = voidedAt;
    }

    public void AddLine(Guid productId, Quantity baseQuantity, Guid? batchId = null)
    {
        if (productId == Guid.Empty)
            throw new ArgumentException("Product is required.");
        if (baseQuantity.IsZero || baseQuantity.IsNegative)
            throw new DomainException("كمية التحويل لازم تكون أكبر من صفر.");
        // 10.1: the same product may appear on several lines, per batch and even twice for one batch; the
        // stock guard adds the lines up per product and per batch, so no line list is ambiguous.
        _lines.Add(new StockTransferLine(Id, productId, baseQuantity, batchId) { LineNo = _lines.Count + 1 });
    }
}

public class StockTransferLine
{
    public Guid Id { get; private set; }
    public Guid TransferId { get; private set; }
    public int LineNo { get; internal set; }
    public Guid ProductId { get; private set; }
    public Quantity BaseQuantity { get; private set; }
    /// <summary>10.1: the batch this line moves, so the destination warehouse keeps the batch balance. Null when the product is not batch-tracked.</summary>
    public Guid? BatchId { get; private set; }

    private StockTransferLine() { }

    internal StockTransferLine(Guid transferId, Guid productId, Quantity baseQuantity, Guid? batchId = null)
    {
        Id = Guid.NewGuid();
        TransferId = transferId;
        ProductId = productId;
        BaseQuantity = baseQuantity;
        BatchId = batchId;
    }
}
