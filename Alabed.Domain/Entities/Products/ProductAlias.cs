namespace Alabed.Domain.Entities.Products;

/// <summary>PO-37/PO-44: alternative names for a product (trade name, OEM number, common misspelling). All aliases are searchable via the tolerant index (SAL-19).</summary>
public class ProductAlias
{
    public Guid Id { get; private set; }
    public Guid ProductId { get; private set; }
    public string Alias { get; private set; }

    private ProductAlias()
    {
        Alias = string.Empty;
    }

    public ProductAlias(Guid productId, string alias)
    {
        if (string.IsNullOrWhiteSpace(alias))
            throw new ArgumentException("Alias is required.");

        Id = Guid.NewGuid();
        ProductId = productId;
        Alias = alias.Trim();
    }

    public void Rename(string alias)
    {
        if (string.IsNullOrWhiteSpace(alias))
            throw new ArgumentException("Alias is required.");
        Alias = alias.Trim();
    }
}
