using Alabed.Domain.Common;

namespace Alabed.Domain.Entities.Products;

/// <summary>
/// Product card (MD-03). Sale price is NOT stored here (D-10): prices live in
/// ProductUnitPrice per price list, and the invoice line keeps its own copy (GEN-04).
/// </summary>
public class Product
{
    private readonly List<ProductUnit> _units = [];

    public Guid Id { get; private set; }
    public string Code { get; private set; }
    public string Name { get; private set; }
    public string? Barcode { get; private set; }
    public Guid? CategoryId { get; private set; }
    public Guid BaseUnitId { get; private set; }
    public bool IsActive { get; private set; }

    /// <summary>BAT-01: expiry/batch tracking flag, off by default.</summary>
    public bool TracksExpiry { get; private set; }

    /// <summary>Optional minimum stock (INV-09), used when inventory tracking is on. DEF-15: MaxStock removed in v1.</summary>
    public Quantity? MinStock { get; private set; }

    /// <summary>Optional last/default purchase cost (piastres, base unit). Prefills purchase lines; posting a purchase refreshes it.</summary>
    public Money? DefaultPurchaseCost { get; private set; }

    public IReadOnlyCollection<ProductUnit> Units => _units.AsReadOnly();

    /// <summary>Sets or clears the default purchase cost; a negative cost is refused.</summary>
    public void SetDefaultPurchaseCost(Money? cost)
    {
        if (cost is { IsNegative: true })
            throw new DomainException("تكلفة الشراء لا تكون بالسالب.");
        DefaultPurchaseCost = cost;
    }

    private Product()
    {
        Code = string.Empty;
        Name = string.Empty;
    }

    public Product(
        string code,
        string name,
        Guid baseUnitId,
        string? barcode = null,
        Guid? categoryId = null,
        bool tracksExpiry = false)
    {
        if (string.IsNullOrWhiteSpace(code))
            throw new ArgumentException("Product code is required.");

        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Product name is required.");

        if (baseUnitId == Guid.Empty)
            throw new ArgumentException("Base unit is required.");

        Id = Guid.NewGuid();
        Code = code.Trim();
        Name = name.Trim();
        Barcode = string.IsNullOrWhiteSpace(barcode) ? null : barcode.Trim();
        CategoryId = categoryId;
        BaseUnitId = baseUnitId;
        IsActive = true;
        TracksExpiry = tracksExpiry;

        _units.Add(new ProductUnit(Id, baseUnitId, Quantity.FromUnits(1), barcode: null));
    }

    /// <summary>Hard-removes a unit row. Only ever called for unused units (PO-46: used ones are archived).</summary>
    public void RemoveUnit(ProductUnit unit)
    {
        if (unit.UnitId == BaseUnitId)
            throw new DomainException("وحدة الأساس لا تحذف.");
        _units.Remove(unit);
    }

    public ProductUnit AddUnit(Guid unitId, Quantity conversionFactor, string? barcode = null)
    {
        if (_units.Any(x => x.UnitId == unitId))
            throw new DomainException("This unit is already assigned to the product.");

        var unit = new ProductUnit(Id, unitId, conversionFactor, barcode);
        _units.Add(unit);
        return unit;
    }

    public void UpdateDetails(string name, string? barcode, Guid? categoryId)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Product name is required.");

        Name = name.Trim();
        Barcode = string.IsNullOrWhiteSpace(barcode) ? null : barcode.Trim();
        CategoryId = categoryId;
    }

    public void SetTracksExpiry(bool tracksExpiry) => TracksExpiry = tracksExpiry;

    public void SetMinStock(Quantity? min) => MinStock = min;

    public void Deactivate() => IsActive = false;

    public void Activate() => IsActive = true;
}
