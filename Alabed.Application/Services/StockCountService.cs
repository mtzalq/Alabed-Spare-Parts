using Alabed.Application.Abstractions;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Stock;
using Alabed.Domain.Services;

namespace Alabed.Application.Services;

/// <summary>
/// INV-08: stocktaking sessions. Draft -> count -> approve; approval writes StockAdjustment
/// movements for the difference between book and counted quantities (T-INV-08a). A surplus
/// without a cost is accepted and flagged "cost unknown" (PO-10/DEF-27, T-INV-11b).
/// Uncounted products are untouched unless adjustUncounted is chosen explicitly (D-05).
/// </summary>
public class StockCountService(
    IStockCountRepository sessions,
    IStockRepository stock,
    IDocumentSequenceRepository sequences,
    IUnitOfWork uow,
    ISystemClock clock)
{
    public async Task<Guid> CreateSessionAsync(DateOnly date, Guid warehouseId, CancellationToken ct = default)
    {
        var session = new StockCountSession(date, warehouseId, clock.UtcNow);
        var number = await sequences.NextNumberAsync(DocumentKind.StocktakingSession, ct);
        session.AssignNumber(number.ToString());
        await sessions.AddAsync(session, ct);
        await uow.SaveChangesAsync(ct);
        return session.Id;
    }

    public async Task SetCountAsync(Guid sessionId, Guid productId, decimal countedQuantity, CancellationToken ct = default)
    {
        var session = await sessions.GetWithLinesAsync(sessionId, ct)
            ?? throw new DomainException("جلسة الجرد غير موجودة");
        if (session.Status == StockCountStatus.Draft)
        {
            // Snapshot the book quantity NOW (when the line is counted), not at approval.
            var book = StockLedger.Replay((await stock.GetMovementsAsync(productId, session.WarehouseId, ct))
                .OrderBy(m => m.Date).ThenBy(m => m.CreatedAt)).QuantityOnHand;
            session.SetCount(productId, InputGuards.RequireNonNegativeUnits(countedQuantity, "الكمية المعدودة"), book);
        }
        else session.SetCount(productId, InputGuards.RequireNonNegativeUnits(countedQuantity, "الكمية المعدودة"));
        await uow.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Approves the session: one StockAdjustment per counted product whose count differs from
    /// the book quantity, then locks the session. With adjustUncounted, products that have
    /// stock in this warehouse but no count line are treated as counted zero.
    /// </summary>
    /// <summary>Delete a counted line from an open session (stocktake line delete).</summary>
    public async Task RemoveCountAsync(Guid sessionId, Guid productId, CancellationToken ct = default)
    {
        var session = await sessions.GetWithLinesAsync(sessionId, ct)
            ?? throw new DomainException("جلسة الجرد غير موجودة.");
        session.RemoveCount(productId);
        await uow.SaveChangesAsync(ct);
    }

    /// <summary>
    /// The products in an open session whose surplus has no known cost yet: no pool average, no earlier
    /// purchase/opening cost. The screen asks for a unit cost for each of these before approving; the
    /// checks here mirror ApproveAsync exactly (a test keeps the two in step).
    /// </summary>
    public async Task<IReadOnlyList<Guid>> SurplusNeedingCostAsync(Guid sessionId, CancellationToken ct = default)
    {
        var session = await sessions.GetWithLinesAsync(sessionId, ct)
            ?? throw new DomainException("جلسة الجرد مش موجودة.");

        var all = await stock.ListAllMovementsAsync(ct);
        var pool = all.Where(m => m.WarehouseId == session.WarehouseId).ToList();
        var result = new List<Guid>();
        foreach (var line in session.Lines)
        {
            var ordered = pool.Where(m => m.ProductId == line.ProductId)
                .OrderBy(m => m.Date).ThenBy(m => m.CreatedAt).ToList();
            var position = StockLedger.Replay(ordered);
            var difference = line.CountedQuantity - (line.BookQuantity ?? position.QuantityOnHand);
            if (difference.Thousandths <= 0) continue;
            if (position.QuantityOnHand.Thousandths > 0 && !position.CostUnknown && position.StockValue.Piastres > 0)
                continue;   // the pool average prices it
            var known = all.Where(m => m.ProductId == line.ProductId && m.UnitCost is { } c && !c.IsZero && !m.CostUnknown
                    && m.MovementType is StockMovementType.PurchaseReceipt or StockMovementType.OpeningBalance)
                .OrderBy(m => m.Date).ThenBy(m => m.CreatedAt).Select(m => m.UnitCost).LastOrDefault();
            if (known is null) result.Add(line.ProductId);
        }
        return result;
    }

    /// <param name="surplusUnitCosts">Typed unit cost (pounds) per product for a surplus that has no pool average and no known earlier cost. A surplus is never stored without a cost.</param>
    public async Task ApproveAsync(Guid sessionId, bool adjustUncounted = false,
        IReadOnlyDictionary<Guid, decimal>? surplusUnitCosts = null, CancellationToken ct = default)
    {
        var session = await sessions.GetWithLinesAsync(sessionId, ct)
            ?? throw new DomainException("جلسة الجرد غير موجودة");
        if (session.Status != StockCountStatus.Draft)
            throw new DomainException("جلسة الجرد معتمدة ولا تعدل");

        var movements = (await stock.ListAllMovementsAsync(ct))
            .Where(m => m.WarehouseId == session.WarehouseId)
            .ToList();

        // product -> (counted, book the counted figure was compared with)
        var plan = new Dictionary<Guid, (Quantity Counted, Quantity? Book)>();
        foreach (var l in session.Lines) plan[l.ProductId] = (l.CountedQuantity, l.BookQuantity);
        if (adjustUncounted)
        {
            foreach (var productId in movements.Select(m => m.ProductId).Distinct())
                plan.TryAdd(productId, (Quantity.Zero, null)); // uncounted = zero, compared with the book now
        }
        if (plan.Count == 0)
            throw new DomainException("جلسة الجرد فاضية: مفيش أي صنف اتعد. اعد الأصناف الأول قبل الاعتماد.");

        var now = clock.UtcNow;
        var all = await stock.ListAllMovementsAsync(ct);
        var pending = new List<StockMovement>();
        var needCost = new List<Guid>();
        foreach (var (productId, (counted, bookAtCount)) in plan)
        {
            var ordered = movements.Where(m => m.ProductId == productId).OrderBy(m => m.Date).ThenBy(m => m.CreatedAt).ToList();
            var position = StockLedger.Replay(ordered);
            var bookNow = position.QuantityOnHand;
            var difference = counted - (bookAtCount ?? bookNow);
            if (difference.IsZero)
                continue;

            if (difference.IsNegative)
            {
                var take = Quantity.FromThousandths(-difference.Thousandths);
                if (take > bookNow)
                    throw new DomainException(
                        "النقص في الجرد أكبر من الرصيد الحالي (حصلت حركة بعد العد). اعد عد الصنف ده من جديد قبل الاعتماد.");
                // The shortage takes the exact pool value. Its unit cost is that value per unit, so a
                // valued shortage is not flagged "cost unknown" (stage-4 probe: it showed as unknown
                // on the item-movement screen although the value was known to the piastre).
                var amount = StockLedger.ExactOutgoingAmount(ordered, take, out var takeUnitCost);
                pending.Add(new StockMovement(productId, session.WarehouseId, null, difference, takeUnitCost,
                    StockMovementType.StockAdjustment, DocumentKind.StocktakingSession, session.Id, now, now,
                    costAmount: amount, businessDate: session.Date, isCancellation: false));
                if (amount is null) pending[^1].MarkUnstamped();
                continue;
            }

            // Surplus: never stored without a cost. Pool average, else the last known cost, else the typed cost.
            Money? unitCost = null; Money? total = null;
            if (position.QuantityOnHand.Thousandths > 0 && !position.CostUnknown && position.StockValue.Piastres > 0)
            {
                var amount = (long)Math.Round(difference.Thousandths * (decimal)position.StockValue.Piastres / position.QuantityOnHand.Thousandths,
                    0, MidpointRounding.AwayFromZero);
                total = Money.FromPiastres(amount);
                unitCost = Money.AverageOf(total.Value, difference);
            }
            else
            {
                unitCost = all.Where(m => m.ProductId == productId && m.UnitCost is { } c && !c.IsZero && !m.CostUnknown
                        && m.MovementType is StockMovementType.PurchaseReceipt or StockMovementType.OpeningBalance)
                    .OrderBy(m => m.Date).ThenBy(m => m.CreatedAt).Select(m => m.UnitCost).LastOrDefault();
                if (unitCost is null && surplusUnitCosts is not null && surplusUnitCosts.TryGetValue(productId, out var typed))
                    unitCost = InputGuards.RequireNonNegativePounds(typed, "تكلفة الزيادة");
                if (unitCost is null) { needCost.Add(productId); continue; }
                total = unitCost.Value.Times(difference);
            }
            pending.Add(new StockMovement(productId, session.WarehouseId, null, difference, unitCost,
                StockMovementType.StockAdjustment, DocumentKind.StocktakingSession, session.Id, now, now,
                costAmount: total, businessDate: session.Date, isCancellation: false));
        }
        if (needCost.Count > 0)
            throw new DomainException(
                $"فيه {needCost.Count} صنف فيه زيادة في الجرد ومالوش سعر تكلفة معروف. اكتب تكلفة الوحدة للأصناف دي قبل الاعتماد (النظام مش بيسجل زيادة من غير تكلفة).");

        foreach (var m in pending) await stock.AddMovementAsync(m, ct);
        foreach (var l in session.Lines.Where(l => l.BookQuantity is null))
            l.RecordBookQuantity(StockLedger.Replay(movements.Where(m => m.ProductId == l.ProductId).OrderBy(m => m.Date).ThenBy(m => m.CreatedAt)).QuantityOnHand);

        session.Approve(now);
        await uow.SaveChangesAsync(ct);
    }
}
