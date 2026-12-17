using Alabed.Domain.Common;
using Alabed.Domain.Entities.Stock;
using Alabed.Domain.Services;

namespace Alabed.Application.Services;

/// <summary>
/// Owner rule (2026-11-30): no balance below zero anywhere. One guard per operation: it adds up
/// what the SAME operation already takes out of a product (and batch), so two lines of one
/// product cannot together exceed the balance. Refusal texts are stable Arabic strings.
/// </summary>
internal sealed class StockGuard
{
    private readonly Dictionary<Guid, long> _taken = new();
    private readonly Dictionary<(Guid, Guid), long> _takenBatch = new();

    /// <param name="movements">Movements of this product in the warehouse being issued from.</param>
    /// <param name="sale">true = selling wording; false = generic wording (void/return).</param>
    public void EnsureCanIssue(
        IReadOnlyList<StockMovement> movements, Guid productId, Guid? batchId, Quantity qty,
        string productName, bool sale)
    {
        _taken.TryGetValue(productId, out var already);
        var onHand = StockLedger.Replay(movements).QuantityOnHand;
        var free = onHand.Thousandths - already;

        if (free <= 0)
            throw new DomainException(sale
                ? $"«{productName}» رصيده صفر، مينفعش يتباع."
                : $"مينفعش: رصيد «{productName}» صفر.");
        if (qty.Thousandths > free)
            throw new DomainException(sale
                ? $"الرصيد المتاح من «{productName}» هو {Quantity.FromThousandths(free)} بس، مينفعش تبيع أكتر من كده."
                : $"مينفعش: رصيد «{productName}» {Quantity.FromThousandths(free)} بس.");
        _taken[productId] = already + qty.Thousandths;

        if (batchId is { } b)
        {
            _takenBatch.TryGetValue((productId, b), out var bAlready);
            var batchFree = movements.Where(m => m.BatchId == b).Sum(m => m.BaseQuantity.Thousandths) - bAlready;
            if (qty.Thousandths > batchFree)
                throw new DomainException(
                    $"رصيد التشغيلة المحددة من «{productName}» هو {Quantity.FromThousandths(Math.Max(0, batchFree))} بس.");
            _takenBatch[(productId, b)] = bAlready + qty.Thousandths;
        }
    }

    /// <summary>Free quantity (thousandths) the product, and the batch when given, still has after what this guard already took.</summary>
    public long FreeThousandths(IReadOnlyList<StockMovement> movements, Guid productId, Guid? batchId)
    {
        _taken.TryGetValue(productId, out var already);
        var free = StockLedger.Replay(movements).QuantityOnHand.Thousandths - already;
        if (batchId is { } b)
        {
            _takenBatch.TryGetValue((productId, b), out var bAlready);
            free = Math.Min(free, movements.Where(m => m.BatchId == b).Sum(m => m.BaseQuantity.Thousandths) - bAlready);
        }
        return free;
    }
}
