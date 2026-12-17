namespace Alabed.Domain.Entities.Stock;

/// <summary>
/// Batch/lot for expiry-tracked products (PO-01, v0.3 section 7.1). Cost is NOT kept per
/// batch (PO-02); the batch only decides which quantity leaves (FEFO suggestion).
/// </summary>
public class StockBatch
{
    public Guid Id { get; private set; }
    public Guid ProductId { get; private set; }
    public string BatchNo { get; private set; }
    public DateOnly? ExpiryDate { get; private set; }
    public DateTime CreatedAt { get; private set; }

    private StockBatch()
    {
        BatchNo = string.Empty;
    }

    public StockBatch(Guid productId, string batchNo, DateOnly? expiryDate, DateTime createdAt)
    {
        if (productId == Guid.Empty)
            throw new ArgumentException("Product is required.", nameof(productId));

        if (string.IsNullOrWhiteSpace(batchNo))
            throw new ArgumentException("Batch number is required.", nameof(batchNo));

        Id = Guid.NewGuid();
        ProductId = productId;
        BatchNo = batchNo.Trim();
        ExpiryDate = expiryDate;
        CreatedAt = createdAt;
    }

    public void UpdateExpiry(DateOnly? expiryDate) => ExpiryDate = expiryDate;
}
