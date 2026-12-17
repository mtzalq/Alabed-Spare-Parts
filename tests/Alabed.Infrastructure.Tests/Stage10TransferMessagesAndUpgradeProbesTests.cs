using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Stock;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>
/// The two things a scope-naming refusal and an index drop usually get wrong: the message must name the scope
/// that ran out with the right number, and a database already at schema 20 must reach 21 with the index dropped
/// cleanly and nothing else depending on it.
/// </summary>
public class Stage10TransferMessagesAndUpgradeProbesTests
{
    private static WarehouseTransferService Transfers(AlabedDbContext ctx) =>
        new(new StockTransferRepository(ctx), new StockRepository(ctx), new CatalogRepository(ctx),
            new SettingsRepository(ctx), new DocumentSequenceRepository(ctx), new UnitOfWork(ctx),
            new FixedClock(DateTime.UtcNow));

    private static async Task<Guid> SeedBatchAsync(SalesPostingTests.Env e, string batchNo, decimal units)
    {
        var batch = new StockBatch(e.Product, batchNo, new DateOnly(2027, 1, 1), DateTime.UtcNow);
        e.Ctx.Add(batch);
        await new StockRepository(e.Ctx).AddMovementAsync(new StockMovement(
            e.Product, e.Warehouse, batch.Id, Quantity.FromThousandths((long)(units * 1000)), Money.FromPiastres(1000),
            StockMovementType.OpeningBalance, DocumentKind.OpeningBalance, Guid.NewGuid(),
            DateTime.UtcNow, DateTime.UtcNow, costAmount: Money.FromPiastres((long)(units * 1000))));
        await e.Ctx.SaveChangesAsync();
        return batch.Id;
    }

    [Fact]
    public async Task The_batch_refusal_names_the_batch_and_its_own_balance()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var batch = await SeedBatchAsync(e, "B-SMALL", 2m);
        var target = await e.Catalog.CreateWarehouseAsync("فرعي");
        var product = await e.Ctx.Products.SingleAsync(p => p.Id == e.Product);

        var ex = await Should.ThrowAsync<DomainException>(() => Transfers(e.Ctx).TransferAsync(
            new DateOnly(2026, 11, 28), e.Warehouse, target, [new StockTransferLineInput(e.Product, 3m, batch)]));

        ex.Message.ShouldBe($"الرصيد المتاح من «{product.Name}» في التشغيلة المختارة بمخزن «الرئيسي» هو 2 فقط.");
    }

    [Fact]
    public async Task The_product_refusal_names_the_product_and_what_is_left_after_the_lines_before_it()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var batch = await SeedBatchAsync(e, "B-1", 3m);
        var batchless = await SeedBatchAsync(e, "B-2", 2m);   // makes the product total 5
        var target = await e.Catalog.CreateWarehouseAsync("فرعي");
        var product = await e.Ctx.Products.SingleAsync(p => p.Id == e.Product);

        // 4 without a batch, then 3 from a batch that has 3: the batch is fine, the product is not (5 - 4 = 1).
        var ex = await Should.ThrowAsync<DomainException>(() => Transfers(e.Ctx).TransferAsync(
            new DateOnly(2026, 11, 28), e.Warehouse, target,
            [new StockTransferLineInput(e.Product, 4m), new StockTransferLineInput(e.Product, 3m, batch)]));

        ex.Message.ShouldBe($"الرصيد المتاح من «{product.Name}» في مخزن «الرئيسي» هو 1 فقط.");
        e.Ctx.ChangeTracker.Clear();
        (await e.Ctx.StockMovements.CountAsync(m => m.SourceDocType == DocumentKind.StockTransfer)).ShouldBe(0);
    }

    [Fact]
    public async Task A_database_at_schema_20_upgrades_to_21_drops_the_unique_index_and_accepts_repeated_lines()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var batch = await SeedBatchAsync(e, "B-1", 5m);
        // Recreate the schema-20 shape: the index was UNIQUE.
        await e.Ctx.Database.ExecuteSqlRawAsync("DROP INDEX IF EXISTS IX_StockTransferLines_TransferId_ProductId_BatchId");
        await e.Ctx.Database.ExecuteSqlRawAsync("CREATE UNIQUE INDEX IX_StockTransferLines_TransferId_ProductId_BatchId ON StockTransferLines (TransferId, ProductId, BatchId)");
        await e.Ctx.Database.ExecuteSqlRawAsync("PRAGMA user_version=20");

        (await SchemaUpgrades.UpgradeToCurrentAsync(e.Ctx)).ShouldBe(21);
        (await SchemaUpgrades.UpgradeToCurrentAsync(e.Ctx)).ShouldBe(21);   // idempotent

        // The index still exists, but it is no longer unique: two lines of the same (transfer, product, batch).
        var transfer = new StockTransfer(new DateOnly(2026, 11, 28), e.Warehouse, await e.Catalog.CreateWarehouseAsync("فرعي"), null, DateTime.UtcNow);
        transfer.SetNumber("T-1");
        transfer.AddLine(e.Product, Quantity.FromUnits(2m), batch);
        transfer.AddLine(e.Product, Quantity.FromUnits(3m), batch);
        e.Ctx.StockTransfers.Add(transfer);
        await e.Ctx.SaveChangesAsync();

        e.Ctx.ChangeTracker.Clear();
        var lines = await e.Ctx.StockTransferLines.Where(l => l.TransferId == transfer.Id).ToListAsync();
        lines.Count.ShouldBe(2);
        lines.ShouldAllBe(l => l.BatchId == batch);
        var unique = await e.Ctx.Database
            .SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM pragma_index_list('StockTransferLines') WHERE name='IX_StockTransferLines_TransferId_ProductId_BatchId' AND \"unique\"=1")
            .SingleAsync();
        unique.ShouldBe(0);
    }
}
