namespace Alabed.Domain.Entities.Pricing;

/// <summary>Named price list such as retail/wholesale (MD-05).</summary>
public class PriceList
{
    public Guid Id { get; private set; }
    public string Name { get; private set; }
    public bool IsDefault { get; private set; }
    public bool IsActive { get; private set; }

    private PriceList()
    {
        Name = string.Empty;
    }

    public PriceList(string name, bool isDefault = false)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Price list name is required.");

        Id = Guid.NewGuid();
        Name = name.Trim();
        IsDefault = isDefault;
        IsActive = true;
    }

    public void Rename(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Price list name is required.");
        Name = name.Trim();
    }

    public void SetDefault(bool isDefault) => IsDefault = isDefault;

    public void Deactivate() => IsActive = false;

    public void Activate() => IsActive = true;
}
