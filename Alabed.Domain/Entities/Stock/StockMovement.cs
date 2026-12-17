using Alabed.Domain.Common;

namespace Alabed.Domain.Entities.Stock;

/// <summary>
/// One line in the stock ledger (P-01): every operation is a movement; balance = sum of
/// movements; cancellation is a reverse movement, never a delete. Movements are immutable
/// except the opening-balance cost correction (PO-10).
/// </summary>
public class StockMovement
{
    public Guid Id { get; private set; }
    public Guid ProductId { get; private set; }
    public Guid WarehouseId { get; private set; }
    public Guid? BatchId { get; private set; }

    /// <summary>Signed: positive = stock in, negative = stock out.</summary>
    public Quantity BaseQuantity { get; private set; }

    /// <summary>Cost per base unit; null when unknown (PO-10).</summary>
    public Money? UnitCost { get; private set; }

    /// <summary>PO-10: this incoming movement was recorded without a cost.</summary>
    public bool CostUnknown { get; private set; }

    public StockMovementType MovementType { get; private set; }
    public DocumentKind SourceDocType { get; private set; }
    public Guid SourceDocId { get; private set; }
    /// <summary>Signed total cost snapshot in piastres; NULL preserves legacy qty x unit-cost behavior.</summary>
    public Money? CostAmount { get; private set; }
    /// <summary>Original sale issue whose remaining cost this receipt/reversal consumes or restores.</summary>
    public Guid? CostLayerId { get; private set; }
    public Guid? SourceLineId { get; private set; }

    /// <summary>Recorded accounting day. NULL means legacy, approximate when inferred from the UTC instant.</summary>
    public DateOnly? BusinessDate { get; private set; }
    /// <summary>NULL for legacy event attribution; never infer cancellation from timestamps.</summary>
    public bool? IsCancellation { get; private set; }
    public DateTime Date { get; private set; }
    public DateTime CreatedAt { get; private set; }

    private StockMovement() { }

    public StockMovement(
        Guid productId,
        Guid warehouseId,
        Guid? batchId,
        Quantity baseQuantity,
        Money? unitCost,
        StockMovementType movementType,
        DocumentKind sourceDocType,
        Guid sourceDocId,
        DateTime date,
        DateTime createdAt,
        Guid? sourceLineId = null,
        Money? costAmount = null,
        Guid? costLayerId = null,
        DateOnly? businessDate = null,
        bool? isCancellation = null)
    {
        if (productId == Guid.Empty)
            throw new ArgumentException("Product is required.", nameof(productId));

        if (warehouseId == Guid.Empty)
            throw new ArgumentException("Warehouse is required.", nameof(warehouseId));

        if (baseQuantity.IsZero)
            throw new ArgumentException("Movement quantity cannot be zero.", nameof(baseQuantity));

        if (sourceDocId == Guid.Empty)
            throw new ArgumentException("Source document is required.", nameof(sourceDocId));

        Id = Guid.NewGuid();
        ProductId = productId;
        WarehouseId = warehouseId;
        BatchId = batchId;
        BaseQuantity = baseQuantity;
        UnitCost = unitCost;
        CostUnknown = unitCost is null;
        MovementType = movementType;
        SourceDocType = sourceDocType;
        SourceDocId = sourceDocId;
        BusinessDate = businessDate;
        IsCancellation = isCancellation;
        Date = date;
        CreatedAt = createdAt;
        SourceLineId = sourceLineId;
        if (costAmount is { } amount && !amount.IsZero && amount.IsNegative != baseQuantity.IsNegative)
            throw new DomainException("Cost amount sign must match quantity.");
        CostAmount = costAmount ?? unitCost?.Times(baseQuantity);
        CostLayerId = costLayerId;
    }

    /// <summary>
    /// PO-58 / PO-10: an outflow from a pool holding unknown-cost units has no exact value. The stamp stays
    /// NULL (replay keeps the legacy average path) and the movement is flagged cost-unknown; UnitCost remains
    /// only as the display fallback.
    /// </summary>
    /// <summary>Metadata only: attaches an original receipt to its document line (purchase posted edit). Quantity, cost and dates never change; refuses a second link.</summary>
    public void LinkSourceLine(Guid lineId)
    {
        if (SourceLineId is not null && SourceLineId != lineId)
            throw new DomainException("Movement is already linked to another line.");
        SourceLineId = lineId;
    }

    public void MarkUnstamped()
    {
        CostAmount = null;
        CostUnknown = true;
    }

    /// <summary>PO-10: correcting the opening balance cost re-triggers recalculation (recompute from movements).</summary>
    public void SetOpeningCost(Money cost)
    {
        if (MovementType != StockMovementType.OpeningBalance)
            throw new DomainException("Only opening balance movements can have their cost corrected.");

        if (cost.IsNegative)
            throw new DomainException("Cost cannot be negative.");

        UnitCost = cost;
        CostAmount = cost.Times(BaseQuantity);
        CostUnknown = false;
    }
}
