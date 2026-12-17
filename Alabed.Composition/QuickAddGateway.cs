using Microsoft.Extensions.DependencyInjection;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.Sales;

namespace Alabed.Composition;

/// <summary>Failed-scan / F6 quick add: one new item with the base unit "قطعة" and a price in the default price list. One scope per call.</summary>
public sealed class QuickAddGateway(IServiceScopeFactory scopes) : IQuickAddGateway
{
    public async Task<ProductHit> CreateAsync(string name, string? barcode, Money price, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var catalogSvc = s.ServiceProvider.GetRequiredService<CatalogService>();
        var catalog = s.ServiceProvider.GetRequiredService<ICatalogRepository>();

        var unit = (await catalog.ListUnitsAsync(ct)).FirstOrDefault(u => u.Name == "قطعة");
        var unitId = unit?.Id ?? await catalogSvc.CreateUnitAsync("قطعة", ct);
        var list = (await catalog.ListPriceListsAsync(ct)).FirstOrDefault(l => l.IsDefault);
        var listId = list?.Id ?? await catalogSvc.CreatePriceListAsync("الافتراضية", isDefault: true, ct);

        if (!string.IsNullOrWhiteSpace(barcode) && await catalog.FindProductByBarcodeAsync(barcode.Trim(), ct) is { } existing)
            throw new DomainException(Alabed.Presentation.Core.Products.ProductMessages.DuplicateBarcode(existing.Name));

        // Collision-proof code: timestamp base plus a counter suffix when that code is already taken.
        var baseCode = $"Q-{DateTime.UtcNow:yyMMddHHmmssfff}";
        var code = baseCode;
        for (var n = 2; await catalog.ProductCodeExistsAsync(code, ct); n++) code = $"{baseCode}-{n}";
        var productId = await catalogSvc.CreateProductAsync(code, name, unitId, barcode, ct: ct);
        var pu = (await catalog.GetProductWithUnitsAsync(productId, ct))!.Units.Single(u => u.UnitId == unitId);
        await catalogSvc.SetProductUnitPriceAsync(pu.Id, listId, price.ToPounds(), ct);

        // The search index is cached; a catalog change must invalidate it (review #3).
        if (s.ServiceProvider.GetService<IProductSearch>() is RepositoryProductSearch search)
            search.Invalidate();

        return new ProductHit(productId, pu.Id, name, "قطعة", code, barcode, null, price);
    }
}
