using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Stock;
using Alabed.Domain.Services;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>
/// Stage 10.1 probes: a warehouse transfer that names a batch must carry that batch into the destination
/// warehouse, so the batch balance and the expiry/FEFO reading are real on both sides.
/// </summary>
public class Stage10TransferBatchProbesTests
{
    private static WarehouseTransferService Transfers(AlabedDbContext ctx) =>
        new(new StockTransferRepository(ctx), new StockRepository(ctx), new CatalogRepository(ctx),
            new SettingsRepository(ctx), new DocumentSequenceRepository(ctx), new UnitOfWork(ctx),
            new FixedClock(DateTime.UtcNow));

    private static async Task<Guid> SeedBatchAsync(SalesPostingTests.Env e, string batchNo, decimal units, long unitCostPiastres)
    {
        var batch = new StockBatch(e.Product, batchNo, new DateOnly(2027, 1, 1), DateTime.UtcNow);
        e.Ctx.Add(batch);
        var stock = new StockRepository(e.Ctx);
        await stock.AddMovementAsync(new StockMovement(
            e.Product, e.Warehouse, batch.Id, Quantity.FromThousandths((long)(units * 1000)),
            Money.FromPiastres(unitCostPiastres), StockMovementType.OpeningBalance, DocumentKind.OpeningBalance,
            Guid.NewGuid(), DateTime.UtcNow, DateTime.UtcNow,
            costAmount: Money.FromPiastres((long)(units * unitCostPiastres))));
        await e.Ctx.SaveChangesAsync();
        return batch.Id;
    }

    [Fact]
    public async Task A_batch_transfer_lands_in_the_destination_warehouse_under_the_same_batch()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var batchId = await SeedBatchAsync(e, "B-1", 5m, 1000);
        var target = await e.Catalog.CreateWarehouseAsync("فرعي");

        await Transfers(e.Ctx).TransferAsync(new DateOnly(2026, 11, 28), e.Warehouse, target,
            [new StockTransferLineInput(e.Product, 3m, batchId)]);

        e.Ctx.ChangeTracker.Clear();
        var rows = await e.Ctx.StockMovements
            .Where(m => m.SourceDocType == DocumentKind.StockTransfer).ToListAsync();
        rows.Count.ShouldBe(2);
        rows.ShouldAllBe(m => m.BatchId == batchId);

        var stock = new StockRepository(e.Ctx);
        var source = StockLedger.Replay((await stock.GetMovementsAsync(e.Product, e.Warehouse))
            .Where(m => m.BatchId == batchId).ToList());
        var destination = StockLedger.Replay((await stock.GetMovementsAsync(e.Product, target))
            .Where(m => m.BatchId == batchId).ToList());
        source.QuantityOnHand.ToUnits().ShouldBe(2m);
        destination.QuantityOnHand.ToUnits().ShouldBe(3m);
        destination.StockValue.Piastres.ShouldBe(3000);
        var line = await e.Ctx.StockTransferLines.SingleAsync();
        line.BatchId.ShouldBe(batchId);
    }

    [Fact]
    public async Task A_batch_with_nothing_in_the_source_warehouse_is_refused_before_anything_is_written()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var batchId = await SeedBatchAsync(e, "B-2", 1m, 1000);
        var target = await e.Catalog.CreateWarehouseAsync("فرعي");

        var ex = await Should.ThrowAsync<DomainException>(() => Transfers(e.Ctx).TransferAsync(
            new DateOnly(2026, 11, 28), e.Warehouse, target,
            [new StockTransferLineInput(e.Product, 5m, batchId)]));

        ex.Message.ShouldContain("التشغيلة المختارة");
        e.Ctx.ChangeTracker.Clear();
        (await e.Ctx.StockMovements.CountAsync(m => m.SourceDocType == DocumentKind.StockTransfer)).ShouldBe(0);
        (await e.Ctx.StockTransfers.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task A_transfer_without_a_batch_keeps_the_old_behaviour()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        await SeedBatchAsync(e, "B-3", 4m, 1000);
        var target = await e.Catalog.CreateWarehouseAsync("فرعي");

        await Transfers(e.Ctx).TransferAsync(new DateOnly(2026, 11, 28), e.Warehouse, target,
            [new StockTransferLineInput(e.Product, 2m)]);

        e.Ctx.ChangeTracker.Clear();
        var rows = await e.Ctx.StockMovements
            .Where(m => m.SourceDocType == DocumentKind.StockTransfer).ToListAsync();
        rows.Count.ShouldBe(2);
        rows.ShouldAllBe(m => m.BatchId == null);
        var stock = new StockRepository(e.Ctx);
        StockLedger.Replay(await stock.GetMovementsAsync(e.Product, target)).QuantityOnHand.ToUnits().ShouldBe(2m);
    }
}
