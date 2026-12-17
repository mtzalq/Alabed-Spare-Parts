namespace Alabed.Domain.Entities.Warehouses;

/// <summary>Warehouse (MD-09), used when inventory tracking is on.</summary>
public class Warehouse
{
    public Guid Id { get; private set; }
    public string Name { get; private set; }
    public bool IsActive { get; private set; }
    /// <summary>PO-65: explicit main warehouse. At most one warehouse is main (zero allowed on migrated multi-warehouse data). Never inferred.</summary>
    public bool IsMain { get; private set; }

    private Warehouse()
    {
        Name = string.Empty;
    }

    public Warehouse(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Warehouse name is required.");

        Id = Guid.NewGuid();
        Name = name.Trim();
        IsActive = true;
    }

    public void Rename(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Warehouse name is required.");
        Name = name.Trim();
    }

    public void MarkMain()
    {
        if (!IsActive) throw new InvalidOperationException("An inactive warehouse cannot be main.");
        IsMain = true;
    }

    public void ClearMain() => IsMain = false;

    public void Deactivate()
    {
        if (IsMain) throw new InvalidOperationException("The main warehouse cannot be deactivated; set another main first.");
        IsActive = false;
    }

    public void Activate() => IsActive = true;
}
