using Alabed.Domain.Common;

namespace Alabed.Domain.Entities.Pricing;

/// <summary>
/// Sale price of a product unit within a price list (MD-05, D-08).
/// Unique per (ProductUnitId, PriceListId).
/// </summary>
public class ProductUnitPrice
{
    public Guid Id { get; private set; }
    public Guid ProductUnitId { get; private set; }
    public Guid PriceListId { get; private set; }
    public Money SalePrice { get; private set; }

    private ProductUnitPrice() { }

    public ProductUnitPrice(Guid productUnitId, Guid priceListId, Money salePrice)
    {
        if (productUnitId == Guid.Empty)
            throw new ArgumentException("Product unit is required.", nameof(productUnitId));

        if (priceListId == Guid.Empty)
            throw new ArgumentException("Price list is required.", nameof(priceListId));

        if (salePrice.IsNegative)
            throw new ArgumentException("Sale price cannot be negative.", nameof(salePrice));

        Id = Guid.NewGuid();
        ProductUnitId = productUnitId;
        PriceListId = priceListId;
        SalePrice = salePrice;
    }

    public void UpdatePrice(Money newPrice)
    {
        if (newPrice.IsNegative)
            throw new ArgumentException("Sale price cannot be negative.", nameof(newPrice));
        SalePrice = newPrice;
    }
}
