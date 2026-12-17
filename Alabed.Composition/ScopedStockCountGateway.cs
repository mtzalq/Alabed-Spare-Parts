using Microsoft.Extensions.DependencyInjection;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.StockCount;

namespace Alabed.Composition;

/// <summary>Adapter from the stock count screen to StockCountService. One DI scope per call; the warehouse is explicitly selected or the marked main.</summary>
public sealed class ScopedStockCountGateway(IServiceScopeFactory scopes) : IStockCountGateway
{

    public async Task<bool> IsTrackingAsync(CancellationToken ct = default)
    { using var s = scopes.CreateScope(); return await s.ServiceProvider.GetRequiredService<SettingsService>().TrackInventoryAsync(ct); }

    public Task<(Guid Id, string Number)> CreateSessionAsync(DateOnly date, CancellationToken ct = default) => CreateSessionForWarehouseAsync(date, null, ct);
    public async Task<(Guid Id, string Number)> CreateSessionForWarehouseAsync(DateOnly date, Guid? warehouseId, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var id = await s.ServiceProvider.GetRequiredService<StockCountService>().CreateSessionAsync(date, await MainWarehouse.RequireAsync(s.ServiceProvider, warehouseId, ct), ct);
        var number = (await s.ServiceProvider.GetRequiredService<IStockCountRepository>().GetWithLinesAsync(id, ct))?.Number ?? "";
        return (id, number);
    }

    public Task<Quantity> BookQuantityAsync(Guid productId, CancellationToken ct = default) => BookQuantityForWarehouseAsync(productId, null, ct);
    public async Task<Quantity> BookQuantityForWarehouseAsync(Guid productId, Guid? warehouseId, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        return (await s.ServiceProvider.GetRequiredService<InventoryService>().GetPositionAsync(productId, await MainWarehouse.RequireAsync(s.ServiceProvider, warehouseId, ct), ct)).QuantityOnHand;
    }

    public async Task SetCountAsync(Guid sessionId, Guid productId, Quantity counted, CancellationToken ct = default)
    { using var s = scopes.CreateScope(); await s.ServiceProvider.GetRequiredService<StockCountService>().SetCountAsync(sessionId, productId, counted.ToUnits(), ct); }

    public async Task RemoveCountAsync(Guid sessionId, Guid productId, CancellationToken ct = default)
    { using var s = scopes.CreateScope(); await s.ServiceProvider.GetRequiredService<StockCountService>().RemoveCountAsync(sessionId, productId, ct); }

    public async Task ApproveAsync(Guid sessionId, CancellationToken ct = default)
    { using var s = scopes.CreateScope(); await s.ServiceProvider.GetRequiredService<StockCountService>().ApproveAsync(sessionId, false, null, ct); }

    public async Task<IReadOnlyList<Guid>> SurplusNeedingCostAsync(Guid sessionId, CancellationToken ct = default)
    { using var s = scopes.CreateScope(); return await s.ServiceProvider.GetRequiredService<StockCountService>().SurplusNeedingCostAsync(sessionId, ct); }

    public async Task ApproveWithCostsAsync(Guid sessionId, IReadOnlyDictionary<Guid, decimal> unitCosts, CancellationToken ct = default)
    { using var s = scopes.CreateScope(); await s.ServiceProvider.GetRequiredService<StockCountService>().ApproveAsync(sessionId, false, unitCosts, ct); }

    public async Task<IReadOnlyList<Alabed.Presentation.Core.StockCount.NegativeBalanceItem>> NegativeBalancesAsync(CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var rows = await s.ServiceProvider.GetRequiredService<NegativeStockService>().GetNegativeBalancesAsync(ct);
        return rows.Select(r => new Alabed.Presentation.Core.StockCount.NegativeBalanceItem(r.ProductName, r.WarehouseName, r.OnHand)).ToList();
    }

    public async Task<IReadOnlyList<Alabed.Presentation.Core.StockCount.NegativeBalanceItem>> ZeroNegativeBalancesAsync(CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var rows = await s.ServiceProvider.GetRequiredService<NegativeStockService>().ZeroNegativeBalancesAsync(ct);
        return rows.Select(r => new Alabed.Presentation.Core.StockCount.NegativeBalanceItem(r.ProductName, r.WarehouseName, r.OnHand)).ToList();
    }
}
