namespace Alabed.Domain.Entities.Products;

/// <summary>Tree-structured product category (MD-02).</summary>
public class ProductCategory
{
    public Guid Id { get; private set; }
    public string Name { get; private set; }
    public Guid? ParentId { get; private set; }
    public bool IsActive { get; private set; }

    private ProductCategory()
    {
        Name = string.Empty;
    }

    public ProductCategory(string name, Guid? parentId = null)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Category name is required.");

        Id = Guid.NewGuid();
        Name = name.Trim();
        ParentId = parentId;
        IsActive = true;
    }

    public void Rename(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Category name is required.");
        Name = name.Trim();
    }

    public void MoveTo(Guid? parentId)
    {
        if (parentId == Id)
            throw new ArgumentException("A category cannot be its own parent.");
        ParentId = parentId;
    }

    public void Deactivate() => IsActive = false;

    public void Activate() => IsActive = true;
}
