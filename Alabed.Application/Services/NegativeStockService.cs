using Alabed.Application.Abstractions;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Documents;
using Alabed.Domain.Entities.Stock;
using Alabed.Domain.Services;

namespace Alabed.Application.Services;

/// <summary>One product/warehouse (and batch, when the negative sits in a batch) below zero.</summary>
public sealed record NegativeBalanceRow(
    Guid ProductId, string ProductName, Guid WarehouseId, string WarehouseName, Guid? BatchId, decimal OnHand);

/// <summary>
/// Old negative balances (from before the "no negative stock" rule). The list is read-only; the
/// zeroing action is an explicit owner button and writes one correction movement per row plus
/// one audit entry. Nothing is deleted or rewritten.
/// </summary>
public class NegativeStockService(
    IStockRepository stock, ICatalogRepository catalog, IUnitOfWork uow, ISystemClock clock,
    IAuditLogRepository? audit = null)
{
    public async Task<IReadOnlyList<NegativeBalanceRow>> GetNegativeBalancesAsync(CancellationToken ct = default)
    {
        var all = await stock.ListAllMovementsAsync(ct);
        var products = (await catalog.ListProductsAsync(ct)).ToDictionary(p => p.Id, p => p.Name);
        var warehouses = (await catalog.ListWarehousesAsync(ct)).ToDictionary(w => w.Id, w => w.Name);
        var rows = new List<NegativeBalanceRow>();

        foreach (var g in all.GroupBy(m => (m.ProductId, m.WarehouseId)))
        {
            var list = g.OrderBy(m => m.Date).ThenBy(m => m.CreatedAt).ToList();
            var onHand = StockLedger.Replay(list).QuantityOnHand;
            var name = products.GetValueOrDefault(g.Key.ProductId, "?");
            var wname = warehouses.GetValueOrDefault(g.Key.WarehouseId, "?");
            if (onHand.Thousandths < 0)
                rows.Add(new NegativeBalanceRow(g.Key.ProductId, name, g.Key.WarehouseId, wname, null, onHand.ToUnits()));
            foreach (var b in list.Where(m => m.BatchId is not null).GroupBy(m => m.BatchId!.Value))
            {
                var bq = b.Sum(m => m.BaseQuantity.Thousandths);
                // a batch deficit is only listed when the product total is not already negative
                if (bq < 0 && onHand.Thousandths >= 0)
                    rows.Add(new NegativeBalanceRow(g.Key.ProductId, name, g.Key.WarehouseId, wname, b.Key,
                        Quantity.FromThousandths(bq).ToUnits()));
            }
        }
        return rows.OrderBy(r => r.ProductName).ThenBy(r => r.WarehouseName).ToList();
    }

    /// <summary>Owner button: adds +|balance| at cost 0 for every negative row, one audit entry. Returns the rows fixed.</summary>
    public async Task<IReadOnlyList<NegativeBalanceRow>> ZeroNegativeBalancesAsync(CancellationToken ct = default)
    {
        var rows = await GetNegativeBalancesAsync(ct);
        if (rows.Count == 0) return rows;

        var docId = Guid.NewGuid();
        var now = clock.UtcNow;
        foreach (var r in rows)
            await stock.AddMovementAsync(new StockMovement(
                r.ProductId, r.WarehouseId, r.BatchId, Quantity.FromUnits(-r.OnHand), Money.Zero,
                StockMovementType.NegativeBalanceCorrection, DocumentKind.StockCorrection, docId, now, now), ct);

        if (audit is not null)
            await audit.AddAsync(new AuditLog(now, "Stock.ZeroNegativeBalances",
                documentKind: DocumentKind.StockCorrection, documentId: docId,
                reason: string.Join("; ", rows.Select(r =>
                    $"{r.ProductName} / {r.WarehouseName}{(r.BatchId is null ? "" : " (تشغيلة)")}: {r.OnHand}"))), ct);
        await uow.SaveChangesAsync(ct);
        return rows;
    }
}
