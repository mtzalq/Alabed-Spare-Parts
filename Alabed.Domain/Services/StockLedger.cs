using Alabed.Domain.Common;
using Alabed.Domain.Entities.Stock;

namespace Alabed.Domain.Services;

/// <summary>
/// Stock valuation by replaying the movement ledger (P-01, PO-03, T-INV-05a/b). Nothing is
/// cached: cost and balance are always recomputed from movements, so voiding a purchase via
/// its reversal movement automatically restores the previous average (T-INV-05b).
/// </summary>
public static class StockLedger
{
    public readonly record struct StockPosition(
        Quantity QuantityOnHand,
        Money? AverageCost,
        Money StockValue,
        bool CostUnknown,
        long RawValue = 0);

    /// <summary>
    /// Replays movements (must be ordered by Date then CreatedAt) and returns the position.
    /// Incoming cost-basis movements (purchase, opening, sales return) update the running
    /// average; a purchase reversal reduces both quantity and value at the ORIGINAL cost so
    /// the average unwinds correctly. Outgoing movements are valued at the running average.
    /// </summary>
    public static StockPosition Replay(IEnumerable<StockMovement> orderedMovements)
    {
        long qty = 0;          // thousandths
        long value = 0;        // piastres
        var costUnknown = false;

        foreach (var m in orderedMovements)
        {
            switch (m.MovementType)
            {
                case StockMovementType.PurchaseReceipt:
                case StockMovementType.OpeningBalance:
                case StockMovementType.SaleReturnReceipt:
                case StockMovementType.TransferIn:
                {
                    qty += m.BaseQuantity.Thousandths;
                    if (m.UnitCost is null)
                    {
                        costUnknown = true; // PO-10: allowed, flagged, profitability imprecise
                    }
                    else
                    {
                        value += CostOf(m);
                    }
                    break;
                }
                case StockMovementType.PurchaseReversal:
                {
                    // Negative-incoming at original cost: removes exactly what the purchase added.
                    qty += m.BaseQuantity.Thousandths; // BaseQuantity is negative here
                    if (m.UnitCost is not null)
                        value += CostOf(m); // CostOf is negative for negative quantities
                    break;
                }
                case StockMovementType.SaleIssue:
                case StockMovementType.PurchaseReturnIssue:
                case StockMovementType.TransferOut:
                case StockMovementType.StockAdjustment:
                case StockMovementType.NegativeBalanceCorrection:
                {
                    var outQty = m.BaseQuantity.Thousandths; // may be negative (out) or positive (adjustment in)
                    if (outQty < 0)
                    {
                        if (m.CostAmount is { } stamped)
                        {
                            // Stamped exact value: the ledger removes what the document charged, so
                            // stock value and COGS agree by construction (no per-unit rounding drift).
                            value += stamped.Piastres; // negative for an outflow
                        }
                        else
                        {
                            // Legacy rows without a stamped value keep the running-average behavior.
                            var avg = qty > 0 ? value / (decimal)qty : 0m;
                            value -= (long)Math.Round(-outQty * avg, 0, MidpointRounding.AwayFromZero);
                        }
                        qty += outQty;
                    }
                    else
                    {
                        qty += outQty;
                        if (m.UnitCost is null) costUnknown = true;
                        else value += CostOf(m);
                    }
                    break;
                }
            }
            // The unknown-cost flag describes units that are still in the pool: once the pool is empty
            // there is nothing unknown left, and a fresh purchase starts a clean pool (review item A).
            if (qty == 0) costUnknown = false;
        }

        Money? average = qty > 0 && !costUnknown
            ? Money.AverageOf(Money.FromPiastres(value), Quantity.FromThousandths(qty))
            : qty > 0 && value > 0
                ? Money.AverageOf(Money.FromPiastres(value), Quantity.FromThousandths(qty))
                : null;

        return new StockPosition(
            Quantity.FromThousandths(qty),
            average,
            Money.FromPiastres(Math.Max(value, 0)),
            costUnknown,
            value);
    }

    /// <summary>
    /// PO-59: true when removing this quantity and value (a reversal at original cost) leaves the pool
    /// non-negative in quantity and, when every unit is costed, in raw value. The Replay display clamp
    /// is defensive only; it must never absorb a negative on a stamped stream.
    /// </summary>
    public static bool CanRemove(IEnumerable<StockMovement> orderedMovements, long quantityThousandths, long valuePiastres)
    {
        var position = Replay(orderedMovements);
        if (position.QuantityOnHand.Thousandths - quantityThousandths < 0) return false;
        return position.CostUnknown || position.RawValue - valuePiastres >= 0;
    }

    /// <summary>
    /// Exact value of an outgoing quantity taken from the current pool: one rounding of
    /// qty x poolValue / poolQty at the total level, never a rounded unit price times quantity.
    /// Drawing the whole remaining pool takes its exact remaining value, so the pool closes at zero.
    /// </summary>
    public static Money? ExactOutgoingAmount(
        IReadOnlyList<StockMovement> orderedMovements, Quantity quantity, out Money? unitCost)
    {
        unitCost = null;
        if (quantity.IsZero || quantity.IsNegative) return null;
        var position = Replay(orderedMovements);
        if (position.QuantityOnHand.Thousandths <= 0) return null;
        // PO-10: a pool holding unknown-cost units has no exact value; keep the flagged legacy path.
        if (position.CostUnknown) return null;

        var onHand = position.QuantityOnHand.Thousandths;
        var poolValue = position.StockValue.Piastres;
        // Never exceed what the pool holds, and a full draw takes exactly the remainder (>= 0),
        // so a fully stamped stream can never need the Math.Max(value, 0) safety clamp.
        var amount = quantity.Thousandths >= onHand
            ? Math.Max(poolValue, 0)
            : Math.Min((long)Math.Round(quantity.Thousandths * (decimal)poolValue / onHand, 0, MidpointRounding.AwayFromZero),
                Math.Max(poolValue, 0));
        unitCost = Money.AverageOf(Money.FromPiastres(amount), quantity);
        return Money.FromPiastres(-amount);
    }

    /// <summary>Current outgoing valuation for a sale at this moment (null when cost unknown).</summary>
    public static Money? CurrentUnitCost(
        IEnumerable<StockMovement> orderedMovements, CostingMethod method)
    {
        var position = Replay(orderedMovements);

        if (method == CostingMethod.WeightedAverage)
            return position.CostUnknown ? null : position.AverageCost;

        // LastPurchasePrice: cost of the most recent costed incoming purchase movement.
        return orderedMovements
            .Where(m => m.MovementType == StockMovementType.PurchaseReceipt && m.UnitCost is not null)
            .Select(m => m.UnitCost)
            .LastOrDefault();
    }

    /// <summary>
    /// Valuation for issue movements: the configured method first; when it yields nothing
    /// usable (unknown cost, or a zero/negative-stock average), falls back to the last
    /// purchase cost and sets fellBack so the caller raises the CostUnknown flag - the
    /// fallback is never silent (approved review item, negative-stock valuation).
    /// </summary>
    public static Money? CurrentUnitCostWithFallback(
        IEnumerable<StockMovement> orderedMovements, CostingMethod method, out bool fellBack)
    {
        var movements = orderedMovements as IReadOnlyList<StockMovement> ?? orderedMovements.ToList();
        fellBack = false;

        var primary = CurrentUnitCost(movements, method);
        if (primary is not null && !primary.Value.IsZero)
            return primary;

        var fallback = movements
            .Where(m => m.MovementType == StockMovementType.PurchaseReceipt && m.UnitCost is not null)
            .Select(m => m.UnitCost)
            .LastOrDefault();

        if (fallback is not null && !fallback.Value.IsZero)
        {
            fellBack = true;
            return fallback;
        }

        return primary;
    }

    private static long CostOf(StockMovement m) =>
        m.CostAmount?.Piastres ?? (long)Math.Round(
            m.BaseQuantity.Thousandths * (decimal)m.UnitCost!.Value.Piastres / Quantity.ThousandthsPerUnit,
            0, MidpointRounding.AwayFromZero);
}
