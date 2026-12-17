using Microsoft.Extensions.DependencyInjection;
using Alabed.Application.Abstractions;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.Sales;

namespace Alabed.Composition;

/// <summary>
/// IProductSearch over the real catalog (G55/G57): loads products + units + aliases +
/// default-list prices from the repositories once, then serves every keystroke from the
/// in-memory tolerant index (SAL-19/PO-32). Call Invalidate() after catalog changes
/// (quick-add from the invoice, import) to rebuild on the next query.
/// </summary>
public sealed class RepositoryProductSearch(IServiceScopeFactory scopeFactory) : IProductSearch
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private InMemoryProductIndex? _index;

    public void Invalidate() => _index = null;

    public async Task<IReadOnlyList<ProductHit>> SearchAsync(string query, int take, CancellationToken ct = default) =>
        await (await GetIndexAsync(ct)).SearchAsync(query, take, ct);

    public async Task<ProductHit?> FindByBarcodeAsync(string barcode, CancellationToken ct = default) =>
        await (await GetIndexAsync(ct)).FindByBarcodeAsync(barcode, ct);

    public async Task<IReadOnlyList<ProductHit>> UnitsOfProductAsync(Guid productId, CancellationToken ct = default) =>
        await (await GetIndexAsync(ct)).UnitsOfProductAsync(productId, ct);

    public async Task<IReadOnlyList<ProductHit>> ListAllAsync(int take, CancellationToken ct = default) =>
        await (await GetIndexAsync(ct)).ListAllAsync(take, ct);

    private async Task<InMemoryProductIndex> GetIndexAsync(CancellationToken ct)
    {
        if (_index is not null)
            return _index;

        await _gate.WaitAsync(ct);
        try
        {
            if (_index is not null)
                return _index;

            using var scope = scopeFactory.CreateScope();
            var catalog = scope.ServiceProvider.GetRequiredService<ICatalogRepository>();

            var products = await catalog.ListProductsWithUnitsAsync(ct);
            var units = (await catalog.ListUnitsAsync(ct)).ToDictionary(u => u.Id, u => u.Name);
            var aliases = await catalog.ListAliasesAsync(ct);
            var aliasByProduct = aliases.GroupBy(a => a.ProductId)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(a => a.Alias).ToList());

            var defaultList = (await catalog.ListPriceListsAsync(ct)).FirstOrDefault(l => l.IsDefault && l.IsActive);
            var prices = defaultList is null
                ? new Dictionary<Guid, Money>()
                : (await catalog.ListPricesAsync(defaultList.Id, ct)).ToDictionary(p => p.ProductUnitId, p => p.SalePrice);

            var otherByUnit = new Dictionary<Guid, List<NamedPrice>>();
            foreach (var list in (await catalog.ListPriceListsAsync(ct)).Where(l => !l.IsDefault && l.IsActive).OrderBy(l => l.Name))
                foreach (var p in await catalog.ListPricesAsync(list.Id, ct))
                {
                    if (!otherByUnit.TryGetValue(p.ProductUnitId, out var l2)) otherByUnit[p.ProductUnitId] = l2 = [];
                    l2.Add(new NamedPrice(list.Name, p.SalePrice));
                }

            var hits = new List<ProductHit>();
            foreach (var product in products.Where(p => p.IsActive))
            {
                aliasByProduct.TryGetValue(product.Id, out var altNames);
                foreach (var unit in product.Units)
                {
                    var hasPrice = prices.TryGetValue(unit.Id, out var price);
                    hits.Add(new ProductHit(
                        product.Id, unit.Id, product.Name,
                        units.TryGetValue(unit.UnitId, out var unitName) ? unitName : string.Empty,
                        Code: product.Code,
                        Barcode: unit.Barcode ?? product.Barcode,
                        AltNames: altNames,
                        DefaultPrice: hasPrice ? price : null,
                        DefaultCost: product.DefaultPurchaseCost is { } bc ? Money.FromPiastres((bc.Piastres * unit.ConversionFactor.Thousandths + 500) / 1000) : null,
                        OtherPrices: otherByUnit.TryGetValue(unit.Id, out var op) ? op : null,
                        BasePerUnit: unit.ConversionFactor.ToUnits(),
                        TracksExpiry: product.TracksExpiry));
                }
            }

            _index = new InMemoryProductIndex(hits);
            return _index;
        }
        finally
        {
            _gate.Release();
        }
    }
}
