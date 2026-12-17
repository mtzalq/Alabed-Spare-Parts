namespace Alabed.Domain.Entities.Stock;

public enum StockCountStatus
{
    Draft = 1,
    Approved = 2,
}

/// <summary>
/// INV-08: a stocktaking session - draft, count, approve. Approval generates StockAdjustment
/// movements for the difference; an approved session is locked forever (T-INV-08a).
/// Products not counted are never adjusted unless the caller explicitly asks (D-05).
/// </summary>
public class StockCountSession
{
    private readonly List<StockCountLine> _lines = [];

    public Guid Id { get; private set; }
    public string? Number { get; private set; }
    public DateOnly Date { get; private set; }
    public Guid WarehouseId { get; private set; }
    public StockCountStatus Status { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? ApprovedAt { get; private set; }

    public IReadOnlyCollection<StockCountLine> Lines => _lines.AsReadOnly();

    private StockCountSession() { }

    public StockCountSession(DateOnly date, Guid warehouseId, DateTime createdAt)
    {
        if (warehouseId == Guid.Empty)
            throw new ArgumentException("Warehouse is required.", nameof(warehouseId));

        Id = Guid.NewGuid();
        Date = date;
        WarehouseId = warehouseId;
        Status = StockCountStatus.Draft;
        CreatedAt = createdAt;
    }

    public void AssignNumber(string number) => Number = number;

    /// <summary>Records (or replaces) the counted quantity for a product. Draft only.</summary>
    public void SetCount(Guid productId, Common.Quantity countedQuantity, Common.Quantity? bookAtCount = null)
    {
        if (Status != StockCountStatus.Draft)
            throw new Common.DomainException("جلسة الجرد معتمدة ولا تعدل");
        if (countedQuantity.IsNegative)
            throw new Common.DomainException("الكمية المعدودة لا يمكن أن تكون سالبة");

        var existing = _lines.FirstOrDefault(l => l.ProductId == productId);
        if (existing is null)
            _lines.Add(new StockCountLine(Id, productId, countedQuantity, bookAtCount));
        else
            existing.UpdateCounted(countedQuantity, bookAtCount);
    }

    /// <summary>Remove a counted line while the session is still a draft.</summary>
    public void RemoveCount(Guid productId)
    {
        if (Status != StockCountStatus.Draft)
            throw new Common.DomainException("جلسة الجرد معتمدة ولا تعدل");
        var line = _lines.FirstOrDefault(l => l.ProductId == productId)
            ?? throw new Common.DomainException("الصنف ده مش موجود في جلسة الجرد.");
        _lines.Remove(line);
    }

    public void Approve(DateTime approvedAt)
    {
        if (Status != StockCountStatus.Draft)
            throw new Common.DomainException("جلسة الجرد معتمدة ولا تعدل");
        Status = StockCountStatus.Approved;
        ApprovedAt = approvedAt;
    }
}

public class StockCountLine
{
    public Guid Id { get; private set; }
    public Guid SessionId { get; private set; }
    public Guid ProductId { get; private set; }
    public Common.Quantity CountedQuantity { get; private set; }
    /// <summary>Book quantity when the line was COUNTED (snapshot): the difference is counted - this, so a sale between counting and approving is never a phantom surplus. Null on legacy lines: approval then uses the book at approval.</summary>
    public Common.Quantity? BookQuantity { get; private set; }

    private StockCountLine() { }

    internal StockCountLine(Guid sessionId, Guid productId, Common.Quantity countedQuantity, Common.Quantity? bookAtCount = null)
    {
        if (productId == Guid.Empty)
            throw new ArgumentException("Product is required.", nameof(productId));

        Id = Guid.NewGuid();
        SessionId = sessionId;
        ProductId = productId;
        CountedQuantity = countedQuantity;
        BookQuantity = bookAtCount;
    }

    internal void UpdateCounted(Common.Quantity counted, Common.Quantity? bookAtCount = null) { CountedQuantity = counted; if (bookAtCount is not null) BookQuantity = bookAtCount; }

    /// <summary>Called once at approval with the replayed book quantity.</summary>
    public void RecordBookQuantity(Common.Quantity book) => BookQuantity = book;
}
