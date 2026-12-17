using Alabed.Application.Abstractions;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Documents;
using Alabed.Domain.Entities.Stock;
using Alabed.Domain.Services;

namespace Alabed.Application.Services;

/// <param name="BatchId">10.1: the batch the line moves. Null on a non-tracked product or a legacy line.</param>
public sealed record StockTransferLineInput(Guid ProductId, decimal Quantity, Guid? BatchId = null);

/// <summary>
/// INV-07: transfer stock between two warehouses. One validated document, one commit: a
/// TransferOut movement on the source warehouse and a TransferIn on the destination per line,
/// valued at the source's running average cost (StockLedger replay stays the only balance
/// truth, INV-02). A refused transfer consumes no sequence number (PO-04).
/// </summary>
public class WarehouseTransferService(
    IStockTransferRepository transfers,
    IStockRepository stock,
    ICatalogRepository catalog,
    ISettingsRepository settingsRepo,
    IDocumentSequenceRepository sequences,
    IUnitOfWork uow,
    ISystemClock clock,
    IAuditLogRepository? audit = null)
{
    private readonly SettingsService _settings = new(settingsRepo);

    public async Task<Guid> TransferAsync(
        DateOnly date, Guid fromWarehouseId, Guid toWarehouseId,
        IReadOnlyList<StockTransferLineInput> lines, string? notes = null, CancellationToken ct = default)
    {
        // Validate everything BEFORE numbering or writing (PO-04, G63).
        if (!await _settings.TrackInventoryAsync(ct))
            throw new DomainException("تحويل المخزون يحتاج تفعيل تتبع المخزون من الإعدادات.");

        var fromWarehouse = await catalog.GetWarehouseAsync(fromWarehouseId, ct)
            ?? throw new DomainException("مخزن المصدر غير موجود.");
        _ = await catalog.GetWarehouseAsync(toWarehouseId, ct)
            ?? throw new DomainException("مخزن الوجهة غير موجود.");
        if (lines.Count == 0)
            throw new DomainException("التحويل بدون أصناف لا يصح.");

        var issueGuard = new StockGuard();
        // What this document already planned per product and per (product, batch): only used to word the
        // refusal correctly (which scope ran out), never as the check itself - the guard is the authority.
        var plannedByProduct = new Dictionary<Guid, long>();
        var plannedByBatch = new Dictionary<(Guid ProductId, Guid BatchId), long>();
        var costing = await _settings.CostingMethodAsync(ct);

        var transfer = new StockTransfer(date, fromWarehouseId, toWarehouseId, notes, clock.UtcNow);
        var lineCosts = new List<(Guid ProductId, Quantity Qty, Money? Cost, Guid? BatchId)>();
        foreach (var input in lines)
        {
            var product = await catalog.GetProductAsync(input.ProductId, ct)
                ?? throw new DomainException($"الصنف غير موجود: {input.ProductId}");
            var qty = InputGuards.RequirePositiveUnits(input.Quantity, $"كمية «{product.Name}» في التحويل");

            var movements = await stock.GetMovementsAsync(input.ProductId, fromWarehouseId, ct);
            var position = StockLedger.Replay(movements);
            var productName = product.Name;
            // 10.1: the guard is handed the PRODUCT's movements so it adds up what this document already took
            // from the product across all its lines, and checks the batch (when one is named) against that
            // batch's own balance. Two batches of one item in one transfer is the normal case, so the batch
            // check must never be measured against the product running total or vice versa.
            var batchMovements = input.BatchId is { } b ? movements.Where(m => m.BatchId == b).ToList() : movements;
            if (input.BatchId is not null && batchMovements.Count == 0)
                throw new DomainException(
                    $"التشغيلة المختارة من «{product.Name}» ملهاش أي رصيد في مخزن «{fromWarehouse.Name}».");
            var batchAvailable = input.BatchId is null
                ? position.QuantityOnHand
                : StockLedger.Replay(batchMovements).QuantityOnHand;
            plannedByProduct.TryGetValue(input.ProductId, out var plannedProduct);
            var productFree = position.QuantityOnHand.Thousandths - plannedProduct;
            var batchFree = input.BatchId is { } lineBatch
                ? batchAvailable.Thousandths - plannedByBatch.GetValueOrDefault((input.ProductId, lineBatch))
                : long.MaxValue;
            try { issueGuard.EnsureCanIssue(movements, input.ProductId, input.BatchId, qty, productName, sale: false); }
            catch (DomainException)
            {
                // The message names the scope that actually ran out: this line's batch, or the product across
                // the lines of this transfer.
                if (input.BatchId is not null && qty.Thousandths > batchFree)
                    throw new DomainException(
                        $"الرصيد المتاح من «{product.Name}» في التشغيلة المختارة بمخزن «{fromWarehouse.Name}» هو {Quantity.FromThousandths(Math.Max(0, batchFree)).ToUnits()} فقط.");
                throw new DomainException(
                    $"الرصيد المتاح من «{product.Name}» في مخزن «{fromWarehouse.Name}» هو {Quantity.FromThousandths(Math.Max(0, productFree)).ToUnits()} فقط.");
            }
            plannedByProduct[input.ProductId] = plannedProduct + qty.Thousandths;
            if (input.BatchId is { } plannedLineBatch)
                plannedByBatch[(input.ProductId, plannedLineBatch)] =
                    plannedByBatch.GetValueOrDefault((input.ProductId, plannedLineBatch)) + qty.Thousandths;

            transfer.AddLine(input.ProductId, qty, input.BatchId);
            lineCosts.Add((input.ProductId, qty, StockLedger.CurrentUnitCost(batchMovements, costing), input.BatchId));
        }

        var number = await sequences.NextNumberAsync(DocumentKind.StockTransfer, ct);
        transfer.SetNumber(number.ToString());
        await transfers.AddAsync(transfer, ct);

        foreach (var (productId, qty, cost, batchId) in lineCosts)
        {
            // Ledger convention: movement Date is the posting instant (as invoice postings do),
            // so replay order is posting order regardless of the document date.
            // 10.1: a batch line takes its cost from that batch's own pool, so the batch balance and the
            // batch's value both land in the destination warehouse instead of vanishing.
            var pool = await stock.GetMovementsAsync(productId, fromWarehouseId, ct);
            var costPool = batchId is { } b ? pool.Where(m => m.BatchId == b).ToList() : pool;
            var outAmount = StockLedger.ExactOutgoingAmount(costPool, qty, out var exactUnitCost);
            var transferOut = new StockMovement(
                productId, fromWarehouseId, batchId, -qty, exactUnitCost ?? cost,
                StockMovementType.TransferOut, DocumentKind.StockTransfer, transfer.Id,
                clock.UtcNow, clock.UtcNow, costAmount: outAmount, businessDate: transfer.Date, isCancellation: false);
            var transferIn = new StockMovement(
                productId, toWarehouseId, batchId, qty, exactUnitCost ?? cost,
                StockMovementType.TransferIn, DocumentKind.StockTransfer, transfer.Id,
                clock.UtcNow, clock.UtcNow, costAmount: outAmount is { } moved ? -moved : null, businessDate: transfer.Date, isCancellation: false);
            if (outAmount is null) { transferOut.MarkUnstamped(); transferIn.MarkUnstamped(); }
            await stock.AddMovementAsync(transferOut, ct);
            await stock.AddMovementAsync(transferIn, ct);
        }

        if (audit is not null)
            await audit.AddAsync(new AuditLog(
                clock.UtcNow, "StockTransfer.Post", documentKind: DocumentKind.StockTransfer,
                documentId: transfer.Id), ct);
        await uow.SaveChangesAsync(ct);
        return transfer.Id;
    }

    /// <summary>
    /// 10.2: voids a posted transfer. Both legs are reversed at the ORIGINAL cost, so the source warehouse gets
    /// back exactly the quantity and the value it lost (a transfer back would re-price at today's average).
    /// Refused when the received goods have already left the destination warehouse, or when it is void already.
    /// </summary>
    public async Task VoidAsync(Guid transferId, string reason, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new DomainException("سبب الإلغاء مطلوب.");

        var transfer = await transfers.GetWithLinesAsync(transferId, ct)
            ?? throw new DomainException("التحويل مش موجود.");
        if (transfer.IsVoided)
            throw new DomainException("التحويل ده ملغي بالفعل.");
        if (!await _settings.TrackInventoryAsync(ct))
            throw new DomainException("إلغاء التحويل يحتاج تفعيل تتبع المخزون من الإعدادات.");

        // Check every line against the destination BEFORE anything is written: goods that already left
        // cannot come back, and a void must never take a warehouse below zero.
        var plan = new List<(Guid ProductId, Quantity Qty, Guid? BatchId, Money? OutCost, Money? InCost, Money? OutUnitCost)>();
        foreach (var line in transfer.Lines)
        {
            var inDest = (await stock.GetMovementsAsync(line.ProductId, transfer.ToWarehouseId, ct))
                .Where(m => m.SourceDocType == DocumentKind.StockTransfer && m.SourceDocId == transfer.Id
                    && m.MovementType == StockMovementType.TransferIn).ToList();
            var outSrc = (await stock.GetMovementsAsync(line.ProductId, transfer.FromWarehouseId, ct))
                .Where(m => m.SourceDocType == DocumentKind.StockTransfer && m.SourceDocId == transfer.Id
                    && m.MovementType == StockMovementType.TransferOut).ToList();
            var received = inDest.FirstOrDefault();
            if (received is null)
                throw new DomainException("حركة الاستلام بتاعة التحويل مش موجودة. الإلغاء مش ممكن.");

            var destPosition = StockLedger.Replay(await stock.GetMovementsAsync(line.ProductId, transfer.ToWarehouseId, ct));
            if (destPosition.QuantityOnHand.Thousandths < line.BaseQuantity.Thousandths)
                throw new DomainException(
                    $"مينفعش نلغي التحويل: «{line.ProductId}» المستلم في المخزن الوجهة اتصرف أو اتحوّل، والمتبقي هناك {destPosition.QuantityOnHand.ToUnits()} بس.");

            plan.Add((line.ProductId, line.BaseQuantity, line.BatchId,
                outSrc.FirstOrDefault()?.CostAmount, received.CostAmount, outSrc.FirstOrDefault()?.UnitCost));
        }

        var now = clock.UtcNow;
        foreach (var (productId, qty, batchId, outCost, inCost, outUnitCost) in plan)
        {
            // Back into the source at the exact value that left it.
            // The source warehouse is an incoming movement, so the ledger values it from the unit cost it left
            // with (an incoming row's stamped amount is not what Replay reads).
            var backIn = new StockMovement(
                productId, transfer.FromWarehouseId, batchId, qty, outUnitCost,
                StockMovementType.TransferIn, DocumentKind.StockTransfer, transfer.Id,
                now, now, costAmount: outCost is { } o ? -o : null, businessDate: transfer.Date, isCancellation: true);
            // Out of the destination at the exact value it received.
            var backOut = new StockMovement(
                productId, transfer.ToWarehouseId, batchId, -qty, null,
                StockMovementType.TransferOut, DocumentKind.StockTransfer, transfer.Id,
                now, now, costAmount: inCost is { } i ? -i : null, businessDate: transfer.Date, isCancellation: true);
            if (outCost is null || inCost is null) { backIn.MarkUnstamped(); backOut.MarkUnstamped(); }
            await stock.AddMovementAsync(backIn, ct);
            await stock.AddMovementAsync(backOut, ct);
        }

        transfer.Void(reason, now);
        if (audit is not null)
            await audit.AddAsync(new AuditLog(
                now, "StockTransfer.Void", documentKind: DocumentKind.StockTransfer,
                documentId: transfer.Id, reason: reason.Trim()), ct);
        await uow.SaveChangesAsync(ct);
    }

    public Task<Alabed.Domain.Entities.Stock.StockTransfer?> GetWithLinesAsync(Guid id, CancellationToken ct = default) =>
        transfers.GetWithLinesAsync(id, ct);

    public Task<IReadOnlyList<Alabed.Domain.Entities.Stock.StockTransfer>> ListAsync(CancellationToken ct = default) =>
        transfers.ListAsync(ct);
}
