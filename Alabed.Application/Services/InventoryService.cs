using Alabed.Application.Abstractions;
using Alabed.Domain.Common;
using Alabed.Domain.Services;
using static Alabed.Domain.Services.StockLedger;

namespace Alabed.Application.Services;

/// <summary>
/// Stock queries over the movement ledger (P-01): balance = sum of movements, cost from
/// replay (PO-03). Only meaningful when TrackInventory is on.
/// </summary>
public class InventoryService(IStockRepository stock, ISettingsRepository settingsRepo)
{
    private readonly SettingsService _settings = new(settingsRepo);

    public async Task<StockPosition> GetPositionAsync(
        Guid productId, Guid warehouseId, CancellationToken ct = default)
    {
        var movements = await stock.GetMovementsAsync(productId, warehouseId, ct);
        return Replay(movements);
    }

    /// <summary>Balances for many products in one warehouse (grid column), base units.</summary>
    public async Task<IReadOnlyList<ProductBalance>> GetBalancesAsync(
        IEnumerable<Guid> productIds, Guid warehouseId, CancellationToken ct = default)
    {
        var result = new List<ProductBalance>();
        foreach (var id in productIds.Distinct())
        {
            var pos = Replay(await stock.GetMovementsAsync(id, warehouseId, ct));
            result.Add(new ProductBalance(id, pos.QuantityOnHand.ToUnits()));
        }
        return result;
    }

    /// <summary>
    /// Early check for the sales screen (Enter / focus leave). <paramref name="quantity"/> is in the
    /// line's unit, <paramref name="conversionFactor"/> converts it to base units (1 for the base unit).
    /// Pass quantity 0 to ask only "is there any stock". Balance &lt;= 0 always refuses.
    /// </summary>
    public async Task<SellCheck> CheckCanSellAsync(
        Guid productId, Guid warehouseId, decimal quantity = 0m, decimal conversionFactor = 1m,
        CancellationToken ct = default)
    {
        var onHand = Replay(await stock.GetMovementsAsync(productId, warehouseId, ct)).QuantityOnHand;
        if (onHand.Thousandths <= 0)
            return new SellCheck(false, onHand.ToUnits(), "الصنف ده رصيده صفر، مينفعش يتباع.");
        var wanted = Quantity.FromUnits(quantity * conversionFactor);
        if (wanted > onHand)
            return new SellCheck(false, onHand.ToUnits(),
                $"الرصيد المتاح {onHand} بس، مينفعش تبيع أكتر من كده.");
        return new SellCheck(true, onHand.ToUnits(), null);
    }

    /// <summary>
    /// The cost a sale of this product in this warehouse is actually stamped with: the pool's exact
    /// average while the pool is fully costed. It used to answer with the configured method's figure,
    /// so under LastPurchasePrice the screen showed a number the books never used (DEF-11).
    /// The setting still does not change what posting stamps - that stays the owner's decision.
    /// </summary>
    public async Task<Money?> GetCurrentUnitCostAsync(
        Guid productId, Guid warehouseId, CancellationToken ct = default)
    {
        var movements = (await stock.GetMovementsAsync(productId, warehouseId, ct))
            .OrderBy(m => m.Date).ThenBy(m => m.CreatedAt).ToList();
        var position = Replay(movements);
        if (!position.CostUnknown && position.QuantityOnHand.Thousandths > 0 && position.AverageCost is { } average)
            return average;
        return CurrentUnitCost(movements, await _settings.CostingMethodAsync(ct));
    }
    /// <summary>
    /// BAT-02: FEFO allocation for a sale - batches with stock, earliest expiry first, each
    /// with the suggested quantity to take (T-BAT-02a). The user can override the suggestion.
    /// </summary>
    public async Task<IReadOnlyList<FefoAllocation>> SuggestFefoAsync(
        Guid productId, Guid warehouseId, decimal quantity, CancellationToken ct = default)
    {
        var movements = await stock.GetMovementsAsync(productId, warehouseId, ct);
        var onHand = movements
            .Where(m => m.BatchId is not null)
            .GroupBy(m => m.BatchId!.Value)
            .ToDictionary(g => g.Key, g => Quantity.FromThousandths(g.Sum(m => m.BaseQuantity.Thousandths)));
        var batches = (await stock.ListBatchesAsync(productId, ct)).ToDictionary(b => b.Id);

        var remaining = Quantity.FromUnits(quantity);
        var rows = new List<FefoAllocation>();
        foreach (var (batchId, available) in onHand
                     .Where(kv => kv.Value > Quantity.Zero)
                     .OrderBy(kv => batches.GetValueOrDefault(kv.Key)?.ExpiryDate ?? DateOnly.MaxValue))
        {
            var batch = batches.GetValueOrDefault(batchId);
            var take = remaining > available ? available : remaining;
            if (take > Quantity.Zero)
                rows.Add(new FefoAllocation(
                    batchId, batch?.BatchNo ?? string.Empty, batch?.ExpiryDate, available, take));
            remaining -= take;
        }
        return rows;
    }
}

/// <summary>BAT-02: one row of a FEFO suggestion - how much this batch holds and how much to take from it.</summary>
public sealed record FefoAllocation(
    Guid BatchId, string BatchNo, DateOnly? ExpiryDate, Quantity Available, Quantity Suggested);

