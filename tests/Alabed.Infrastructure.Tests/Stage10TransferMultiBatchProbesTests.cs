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
/// Stage 10.1 defect (reported from the WPF side): a transfer with two lines of the SAME item from two
/// DIFFERENT batches was refused, because the batch line was measured against the batch balance minus what the
/// product-level running total had already taken. Each line must be measured against its own batch, and the
/// product across the operation's lines.
/// </summary>
public class Stage10TransferMultiBatchProbesTests
{
    private static WarehouseTransferService Transfers(AlabedDbContext ctx) =>
        new(new StockTransferRepository(ctx), new StockRepository(ctx), new CatalogRepository(ctx),
            new SettingsRepository(ctx), new DocumentSequenceRepository(ctx), new UnitOfWork(ctx),
            new FixedClock(DateTime.UtcNow));

    private static async Task<Guid> SeedBatchAsync(SalesPostingTests.Env e, string batchNo, decimal units, long unitCostPiastres)
    {
        var batch = new StockBatch(e.Product, batchNo, new DateOnly(2027, 1, 1), DateTime.UtcNow);
        e.Ctx.Add(batch);
        await new StockRepository(e.Ctx).AddMovementAsync(new StockMovement(
            e.Product, e.Warehouse, batch.Id, Quantity.FromThousandths((long)(units * 1000)),
            Money.FromPiastres(unitCostPiastres), StockMovementType.OpeningBalance, DocumentKind.OpeningBalance,
            Guid.NewGuid(), DateTime.UtcNow, DateTime.UtcNow,
            costAmount: Money.FromPiastres((long)(units * unitCostPiastres))));
        await e.Ctx.SaveChangesAsync();
        return batch.Id;
    }

    [Fact]
    public async Task Two_lines_of_the_same_item_from_two_batches_are_accepted()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var oldBatch = await SeedBatchAsync(e, "B-OLD", 5m, 1000);
        var newBatch = await SeedBatchAsync(e, "B-NEW", 9m, 1000);
        var target = await e.Catalog.CreateWarehouseAsync("فرعي");

        await Transfers(e.Ctx).TransferAsync(new DateOnly(2026, 11, 28), e.Warehouse, target,
            [new StockTransferLineInput(e.Product, 2m, oldBatch), new StockTransferLineInput(e.Product, 8m, newBatch)]);

        e.Ctx.ChangeTracker.Clear();
        var stock = new StockRepository(e.Ctx);
        var destination = await stock.GetMovementsAsync(e.Product, target);
        StockLedger.Replay(destination).QuantityOnHand.ToUnits().ShouldBe(10m);
        StockLedger.Replay(destination.Where(m => m.BatchId == oldBatch).ToList()).QuantityOnHand.ToUnits().ShouldBe(2m);
        StockLedger.Replay(destination.Where(m => m.BatchId == newBatch).ToList()).QuantityOnHand.ToUnits().ShouldBe(8m);
        var lines = await e.Ctx.StockTransferLines.OrderBy(l => l.LineNo).ToListAsync();
        lines.Count.ShouldBe(2);
        lines.Select(l => l.BatchId).ShouldBe([oldBatch, newBatch]);
    }

    [Fact]
    public async Task Two_lines_from_the_same_batch_add_up_and_the_second_one_is_refused_when_it_overdraws()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var batch = await SeedBatchAsync(e, "B-1", 5m, 1000);
        var target = await e.Catalog.CreateWarehouseAsync("فرعي");

        // 2 + 3 = 5 exactly: accepted.
        await Transfers(e.Ctx).TransferAsync(new DateOnly(2026, 11, 28), e.Warehouse, target,
            [new StockTransferLineInput(e.Product, 2m, batch), new StockTransferLineInput(e.Product, 3m, batch)]);
        e.Ctx.ChangeTracker.Clear();
        StockLedger.Replay(await new StockRepository(e.Ctx).GetMovementsAsync(e.Product, target)).QuantityOnHand.ToUnits().ShouldBe(5m);

        // 2 + 4 against a 5-unit batch: refused, and nothing is written for that attempt.
        await using var f = await SalesPostingTests.Env.CreateAsync(true);
        var batch2 = await SeedBatchAsync(f, "B-2", 5m, 1000);
        var target2 = await f.Catalog.CreateWarehouseAsync("فرعي");
        var ex = await Should.ThrowAsync<DomainException>(() => Transfers(f.Ctx).TransferAsync(
            new DateOnly(2026, 11, 28), f.Warehouse, target2,
            [new StockTransferLineInput(f.Product, 2m, batch2), new StockTransferLineInput(f.Product, 4m, batch2)]));
        ex.Message.ShouldContain("التشغيلة");
        f.Ctx.ChangeTracker.Clear();
        (await f.Ctx.StockMovements.CountAsync(m => m.SourceDocType == DocumentKind.StockTransfer)).ShouldBe(0);
    }

    [Fact]
    public async Task A_line_that_overdraws_its_own_batch_is_refused_even_when_the_product_has_enough()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var small = await SeedBatchAsync(e, "B-SMALL", 2m, 1000);
        await SeedBatchAsync(e, "B-BIG", 50m, 1000);
        var target = await e.Catalog.CreateWarehouseAsync("فرعي");

        var ex = await Should.ThrowAsync<DomainException>(() => Transfers(e.Ctx).TransferAsync(
            new DateOnly(2026, 11, 28), e.Warehouse, target, [new StockTransferLineInput(e.Product, 3m, small)]));
        ex.Message.ShouldContain("التشغيلة المختارة");
        e.Ctx.ChangeTracker.Clear();
        (await e.Ctx.StockMovements.CountAsync(m => m.SourceDocType == DocumentKind.StockTransfer)).ShouldBe(0);
    }

    [Fact]
    public async Task A_no_batch_line_and_a_batch_line_of_the_same_item_add_up_to_the_product_balance()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var batch = await SeedBatchAsync(e, "B-1", 9m, 1000);
        var target = await e.Catalog.CreateWarehouseAsync("فرعي");

        // 9 on hand: a batch-less 4 plus a batch 5 = 9, accepted; then the same shape asking 4 + 6 = 10 is refused.
        await Transfers(e.Ctx).TransferAsync(new DateOnly(2026, 11, 28), e.Warehouse, target,
            [new StockTransferLineInput(e.Product, 4m), new StockTransferLineInput(e.Product, 5m, batch)]);
        e.Ctx.ChangeTracker.Clear();
        StockLedger.Replay(await new StockRepository(e.Ctx).GetMovementsAsync(e.Product, target)).QuantityOnHand.ToUnits().ShouldBe(9m);

        await using var f = await SalesPostingTests.Env.CreateAsync(true);
        var batch2 = await SeedBatchAsync(f, "B-1", 9m, 1000);
        var target2 = await f.Catalog.CreateWarehouseAsync("فرعي");
        var ex = await Should.ThrowAsync<DomainException>(() => Transfers(f.Ctx).TransferAsync(
            new DateOnly(2026, 11, 28), f.Warehouse, target2,
            [new StockTransferLineInput(f.Product, 4m), new StockTransferLineInput(f.Product, 6m, batch2)]));
        ex.Message.ShouldContain("مخزن");
        f.Ctx.ChangeTracker.Clear();
        (await f.Ctx.StockMovements.CountAsync(m => m.SourceDocType == DocumentKind.StockTransfer)).ShouldBe(0);
    }
}
