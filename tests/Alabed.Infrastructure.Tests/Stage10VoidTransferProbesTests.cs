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
/// Stage 10.2 probes: a posted transfer can be voided, and the void puts back exactly the quantity and the
/// value the source warehouse lost (a transfer back would re-price at today's average: 100 -> 166.67).
/// </summary>
public class Stage10VoidTransferProbesTests
{
    private static WarehouseTransferService Transfers(AlabedDbContext ctx) =>
        new(new StockTransferRepository(ctx), new StockRepository(ctx), new CatalogRepository(ctx),
            new SettingsRepository(ctx), new DocumentSequenceRepository(ctx), new UnitOfWork(ctx),
            new FixedClock(DateTime.UtcNow));

    private static async Task<(Guid Transfer, Guid Target)> SeedAsync(SalesPostingTests.Env e, decimal units)
    {
        var sup = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        var pid = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            new DateOnly(2026, 11, 27), sup, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 7m, 100m / 7m)]));
        await e.Purchase.PostAsync(pid);
        var target = await e.Catalog.CreateWarehouseAsync("فرعي");
        var transfer = await Transfers(e.Ctx).TransferAsync(new DateOnly(2026, 11, 28), e.Warehouse, target,
            [new StockTransferLineInput(e.Product, units)]);
        return (transfer, target);
    }

    [Fact]
    public async Task Void_returns_the_same_quantity_and_value_to_the_source_warehouse()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var (transferId, target) = await SeedAsync(e, 3m);
        e.Ctx.ChangeTracker.Clear();
        var stock = new StockRepository(e.Ctx);
        StockLedger.Replay(await stock.GetMovementsAsync(e.Product, e.Warehouse)).StockValue.Piastres.ShouldBe(10003 - 4287);
        StockLedger.Replay(await stock.GetMovementsAsync(e.Product, target)).StockValue.Piastres.ShouldBe(4287);

        await Transfers(e.Ctx).VoidAsync(transferId, "تحويل بالخطأ");
        e.Ctx.ChangeTracker.Clear();
        var source = StockLedger.Replay(await stock.GetMovementsAsync(e.Product, e.Warehouse));
        var destination = StockLedger.Replay(await stock.GetMovementsAsync(e.Product, target));
        source.QuantityOnHand.ToUnits().ShouldBe(7m);
        source.StockValue.Piastres.ShouldBe(10003);   // exactly what it was before the transfer
        destination.QuantityOnHand.ToUnits().ShouldBe(0m);
        destination.StockValue.Piastres.ShouldBe(0);
        var transfer = await e.Ctx.StockTransfers.SingleAsync();
        transfer.IsVoided.ShouldBeTrue();
        transfer.VoidReason.ShouldBe("تحويل بالخطأ");
    }

    [Fact]
    public async Task Void_is_refused_when_the_received_goods_already_left_the_destination()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var (transferId, target) = await SeedAsync(e, 3m);
        // 1 unit of the received 3 leaves the destination warehouse.
        await new StockRepository(e.Ctx).AddMovementAsync(new StockMovement(
            e.Product, target, null, Quantity.FromThousandths(-1000), null,
            StockMovementType.SaleIssue, DocumentKind.SalesInvoice, Guid.NewGuid(),
            DateTime.UtcNow.AddMinutes(1), DateTime.UtcNow.AddMinutes(1)));
        await e.Ctx.SaveChangesAsync();
        e.Ctx.ChangeTracker.Clear();

        var ex = await Should.ThrowAsync<DomainException>(() => Transfers(e.Ctx).VoidAsync(transferId, "غلط"));
        ex.Message.ShouldContain("مينفعش نلغي التحويل");
        e.Ctx.ChangeTracker.Clear();
        (await e.Ctx.StockTransfers.SingleAsync()).IsVoided.ShouldBeFalse();
        (await e.Ctx.StockMovements.CountAsync(m => m.IsCancellation == true)).ShouldBe(0);
    }

    [Fact]
    public async Task Voiding_twice_is_refused_and_an_empty_reason_is_refused()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var (transferId, _) = await SeedAsync(e, 2m);

        (await Should.ThrowAsync<DomainException>(() => Transfers(e.Ctx).VoidAsync(transferId, "  ")))
            .Message.ShouldContain("سبب الإلغاء مطلوب");
        await Transfers(e.Ctx).VoidAsync(transferId, "تصحيح");
        (await Should.ThrowAsync<DomainException>(() => Transfers(e.Ctx).VoidAsync(transferId, "تاني")))
            .Message.ShouldContain("ملغي بالفعل");
    }
}
