using Microsoft.Extensions.DependencyInjection;
using Alabed.Application.Services;

/// <summary>Shared seeding helpers for tests that run through the real host.</summary>
public static class TestSeed
{
    /// <summary>Approves a count so the product has stock in the main warehouse (the no-negative rule refuses sales at zero balance). A count leaves no purchase-cost history, so price suggestions are unaffected.</summary>
    public static async Task SeedStockAsync(IServiceProvider services, Guid productId, decimal qty)
    {
        using var s = services.CreateScope();
        var sp = s.ServiceProvider;
        var wh = (await sp.GetRequiredService<Alabed.Application.Abstractions.ICatalogRepository>().ListWarehousesAsync()).FirstOrDefault()?.Id
                 ?? await sp.GetRequiredService<CatalogService>().CreateWarehouseAsync("الرئيسي");
        var svc = sp.GetRequiredService<StockCountService>();
        var session = await svc.CreateSessionAsync(DateOnly.FromDateTime(DateTime.Today), wh);
        await svc.SetCountAsync(session, productId, qty);
        // Review item A: a surplus with no known cost is refused, so the seed supplies a typed unit cost (premise change).
        await svc.ApproveAsync(session, false, new Dictionary<Guid, decimal> { [productId] = 1m });
    }
}
