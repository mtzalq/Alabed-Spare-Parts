using Microsoft.Extensions.DependencyInjection;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Products;
using Alabed.Presentation.Core.Products;
using Alabed.Presentation.Core.Sales;
using Alabed.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Alabed.Composition;

/// <summary>New item card: product, extra units, OEM and alternate names as aliases, minimum stock, price in the default list. One scope per call.</summary>
public sealed class ProductCardGateway(IServiceScopeFactory scopes) : IProductCardGateway
{
    public async Task<string> CreateAsync(ProductCardInput input, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var sp = s.ServiceProvider;
        var svc = sp.GetRequiredService<CatalogService>();
        var catalog = sp.GetRequiredService<ICatalogRepository>();

        async Task<Guid> UnitId(string name) => (await catalog.ListUnitsAsync(ct)).FirstOrDefault(u => u.Name == name)?.Id ?? await svc.CreateUnitAsync(name, ct);

        if (!string.IsNullOrWhiteSpace(input.Barcode) && await catalog.FindProductByBarcodeAsync(input.Barcode, ct) is { } dup)
            throw new DomainException(ProductMessages.DuplicateBarcode(dup.Name));
        var units = new List<CatalogService.ProductUnitInput> { new(await UnitId(input.BaseUnitName), 1) };
        foreach (var (unitName, factor) in input.ExtraUnits) units.Add(new(await UnitId(unitName), factor));
        if (input.Price is not null && !(await catalog.ListPriceListsAsync(ct)).Any(l => l.IsDefault))
            await svc.CreatePriceListAsync("الافتراضية", isDefault: true, ct);
        // DEF-103: the backend call is atomic (one unit of work).
        var id = await svc.CreateProductAsync(input.Name, input.Code, input.Barcode, null, input.Aliases, units,
            input.MinStock?.ToUnits(), input.Price?.ToPounds(), ct, purchaseCost: input.PurchaseCost?.ToPounds());
        await ApplyExtraPrices(svc, catalog, id, input.ExtraPrices, ct);
        if (sp.GetService<IProductSearch>() is RepositoryProductSearch search) search.Invalidate();
        return (await catalog.GetProductAsync(id, ct))!.Code;
    }

    /// <summary>Named extra prices of the base unit. Null input = leave as is. A name that does not exist yet becomes a price list; a row that was removed is cleared.</summary>
    private static async Task ApplyExtraPrices(CatalogService svc, ICatalogRepository catalog, Guid productId, IReadOnlyList<(string Name, Money Price)>? rows, CancellationToken ct)
    {
        if (rows is null) return;
        var lists = (await catalog.ListPriceListsAsync(ct)).ToList();
        var baseUnitId = (await svc.GetProductUnitsAsync(productId, ct)).First(r => r.IsBase).ProductUnitId;
        var existing = (await svc.GetProductPricesAsync(productId, ct)).Where(r => r.IsBase).ToList();
        var sets = new List<CatalogService.SetProductPriceInput>();
        var keep = new HashSet<Guid>();
        foreach (var (name, price) in rows)
        {
            var id = lists.FirstOrDefault(l => !l.IsDefault && l.Name == name)?.Id ?? await svc.CreatePriceListAsync(name, false, ct);
            keep.Add(id); sets.Add(new(baseUnitId, id, price.ToPounds()));
        }
        foreach (var r in existing)
            if (!keep.Contains(r.PriceListId) && lists.FirstOrDefault(l => l.Id == r.PriceListId) is { IsDefault: false })
                sets.Add(new(baseUnitId, r.PriceListId, null));
        if (sets.Count > 0) await svc.SetProductPricesAsync(productId, sets, ct);
    }

    private static string Norm(string s) => string.Join(' ', s.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).ToLowerInvariant();

    private static async Task<(Product P, Guid? ListId, Money? Price, string BaseName, IReadOnlyList<UnitData> Units)> Read(IServiceProvider sp, ICatalogRepository catalog, Product p, CancellationToken ct)
    {
        var full = (await catalog.GetProductWithUnitsAsync(p.Id, ct))!;
        var list = (await catalog.ListPriceListsAsync(ct)).FirstOrDefault(l => l.IsDefault);
        Money? price = null;
        if (list is not null)
        {
            var bu = full.Units.Single(u => u.UnitId == full.BaseUnitId);
            price = (await catalog.GetPriceAsync(bu.Id, list.Id, ct))?.SalePrice;
        }
        var rows = await sp.GetRequiredService<CatalogService>().GetProductUnitsAsync(p.Id, ct);
        var baseName = rows.FirstOrDefault(r => r.IsBase)?.UnitName ?? "قطعة";
        var others = rows.Where(r => !r.IsBase).Select(r => new UnitData(r.UnitName, (long)r.ConversionFactor, r.IsArchived)).ToList();
        return (full, list?.Id, price, baseName, others);
    }

    public async Task<ProductSummary?> FindByNameAsync(string name, string? exceptCode = null, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var catalog = s.ServiceProvider.GetRequiredService<ICatalogRepository>();
        var svc = s.ServiceProvider.GetRequiredService<CatalogService>();
        var hit = (await svc.FindProductsByNameAsync(name, ct)).FirstOrDefault(p => p.Code != exceptCode);
        if (hit is null) return null;
        return new ProductSummary(hit.Code, hit.Name, hit.Barcode, hit.IsActive, (await Read(s.ServiceProvider, catalog, hit, ct)).Price);
    }

    public async Task<IReadOnlyList<ProductSummary>> SearchAsync(string query, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var catalog = s.ServiceProvider.GetRequiredService<ICatalogRepository>();
        var q = Norm(query);
        var aliases = (await catalog.ListAliasesAsync(ct)).ToLookup(a => a.ProductId);
        var hits = (await catalog.ListProductsAsync(ct)).Where(p =>
            Norm(p.Name).Contains(q) || Norm(p.Code).Contains(q) || (p.Barcode is not null && p.Barcode.Contains(query.Trim()))
            || aliases[p.Id].Any(a => Norm(a.Alias).Contains(q))).OrderBy(p => p.Name).Take(30).ToList();
        var list = new List<ProductSummary>();
        foreach (var p in hits) list.Add(new ProductSummary(p.Code, p.Name, p.Barcode, p.IsActive, (await Read(s.ServiceProvider, catalog, p, ct)).Price));
        return list;
    }

    public async Task<ProductCardData?> LoadAsync(string code, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var catalog = s.ServiceProvider.GetRequiredService<ICatalogRepository>();
        var p = (await catalog.ListProductsAsync(ct)).FirstOrDefault(x => x.Code == code);
        if (p is null) return null;
        var r = await Read(s.ServiceProvider, catalog, p, ct);
        var aliases = (await catalog.ListAliasesAsync(ct)).Where(a => a.ProductId == p.Id).Select(a => a.Alias).ToList();
        return new ProductCardData(p.Code, p.Name, p.Barcode, p.IsActive, aliases, r.BaseName, r.Units, p.MinStock, r.Price, r.P.DefaultPurchaseCost,
            (await s.ServiceProvider.GetRequiredService<CatalogService>().GetProductPricesAsync(p.Id, ct))
                .Where(x => x.IsBase && x.PriceListName != "الافتراضية").Select(x => new PriceData(x.PriceListName, Money.FromPounds(x.SalePrice))).ToList());
    }

    public async Task<IReadOnlyList<MovementLine>> MovementsAsync(string code, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var p = (await s.ServiceProvider.GetRequiredService<ICatalogRepository>().ListProductsAsync(ct)).FirstOrDefault(x => x.Code == code)
            ?? throw new DomainException("الصنف مش موجود.");
        var rows = await s.ServiceProvider.GetRequiredService<ReportsService>().GetItemMovementsAsync(p.Id, null, ct);
        return rows.Select(r => new MovementLine(r.Date, r.IsCancellation == true ? "إلغاء " + SourceText(r.SourceDocType) : r.IsCancellation is null ? "حركة قديمة (نوع التأثير غير مؤكد)" : TypeText(r.MovementType), SourceText(r.SourceDocType), r.WarehouseName, r.BaseQuantity, r.UnitCost, r.CostUnknown, r.RunningOnHand, r.BusinessDate, r.ApproximateBusinessDate, r.IsCancellation)).ToList();
    }

    private static string TypeText(StockMovementType t) => t switch
    {
        StockMovementType.PurchaseReceipt => "شراء",
        StockMovementType.PurchaseReversal => "إلغاء شراء",
        StockMovementType.SaleIssue => "بيع",
        StockMovementType.SaleReturnReceipt => "مرتجع بيع",
        StockMovementType.PurchaseReturnIssue => "مرتجع شراء",
        StockMovementType.OpeningBalance => "رصيد افتتاحي",
        StockMovementType.StockAdjustment => "تسوية جرد",
        _ => "حركة"
    };

    private static string SourceText(DocumentKind k) => k switch
    {
        DocumentKind.SalesInvoice => "فاتورة بيع",
        DocumentKind.PurchaseInvoice => "فاتورة شراء",
        DocumentKind.SalesReturn => "مرتجع بيع",
        DocumentKind.PurchaseReturn => "مرتجع شراء",
        DocumentKind.StocktakingSession => "جرد",
        DocumentKind.OpeningBalance => "رصيد افتتاحي",
        _ => ""
    };

    public async Task<string?> UpdateAsync(string code, ProductCardInput input, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var sp = s.ServiceProvider;
        var svc = sp.GetRequiredService<CatalogService>();
        var catalog = sp.GetRequiredService<ICatalogRepository>();
        var p = (await catalog.ListProductsAsync(ct)).FirstOrDefault(x => x.Code == code) ?? throw new DomainException("الصنف ده مش موجود. دوّر عليه تاني.");
        if (!string.IsNullOrWhiteSpace(input.Barcode) && await catalog.FindProductByBarcodeAsync(input.Barcode, ct) is { } dup && dup.Id != p.Id)
            throw new DomainException(ProductMessages.DuplicateBarcode(dup.Name));
        if (input.Price is not null && !(await catalog.ListPriceListsAsync(ct)).Any(l => l.IsDefault))
            await svc.CreatePriceListAsync("الافتراضية", isDefault: true, ct);
        await svc.UpdateProductAsync(p.Id, input.Name, input.Barcode, null, input.Aliases, input.MinStock?.ToUnits(), input.Price?.ToPounds(), ct, purchaseCost: input.PurchaseCost?.ToPounds(), clearPurchaseCost: input.PurchaseCost is null);   // the box shows the saved cost, so an empty box means clear it

        var current = await svc.GetProductUnitsAsync(p.Id, ct);
        var archivedNote = new List<string>();
        foreach (var name in input.RemovedUnits ?? [])
        {
            var row = current.FirstOrDefault(r => !r.IsBase && r.UnitName == name);
            if (row is null) continue;
            if (await svc.RemoveProductUnitAsync(p.Id, row.ProductUnitId, ct) == CatalogService.ProductUnitRemoveResult.Archived) archivedNote.Add(name);
        }
        current = await svc.GetProductUnitsAsync(p.Id, ct);
        foreach (var (unitName, factor) in input.ExtraUnits)
        {
            var row = current.FirstOrDefault(r => !r.IsBase && r.UnitName == unitName);
            if (row is null)
            {
                var unitId = (await catalog.ListUnitsAsync(ct)).FirstOrDefault(u => u.Name == unitName)?.Id ?? await svc.CreateUnitAsync(unitName, ct);
                await svc.AddProductUnitAsync(p.Id, unitId, factor, null, ct);
            }
            else if (!row.IsArchived && (long)row.ConversionFactor != factor)
                await svc.UpdateProductUnitAsync(p.Id, row.ProductUnitId, factor, row.Barcode, ct);
        }
        await ApplyExtraPrices(svc, catalog, p.Id, input.ExtraPrices, ct);
        if (sp.GetService<IProductSearch>() is RepositoryProductSearch search) search.Invalidate();
        return archivedNote.Count == 0 ? null : $"الوحدة ({string.Join("، ", archivedNote)}) اتستخدمت في فواتير قبل كده، فاتوقفت من الإدخال وفضلت ظاهرة في الفواتير القديمة.";
    }

    public async Task SetActiveAsync(string code, bool active, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var sp = s.ServiceProvider;
        var catalog = sp.GetRequiredService<ICatalogRepository>();
        var svc = sp.GetRequiredService<CatalogService>();
        var p = (await catalog.ListProductsAsync(ct)).FirstOrDefault(x => x.Code == code) ?? throw new DomainException("الصنف ده مش موجود. دوّر عليه تاني.");
        if (active) await svc.UnarchiveProductAsync(p.Id, ct); else await svc.ArchiveProductAsync(p.Id, ct);
        if (sp.GetService<IProductSearch>() is RepositoryProductSearch search) search.Invalidate();
    }
}
