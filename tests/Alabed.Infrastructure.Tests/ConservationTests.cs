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

/// <summary>PO-58: a stamped outflow value is the sole authoritative value, so ledger and COGS agree exactly.</summary>
public class ConservationTests
{
    private static async Task<(SalesPostingTests.Env E, Guid Sale)> SeedPoolAsync(
        decimal qty, decimal cost, decimal sellQty, decimal price)
    {
        var e = await SalesPostingTests.Env.CreateAsync(true);
        var sup = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        var pid = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            new DateOnly(2026, 11, 27), sup, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, qty, cost)]));
        await e.Purchase.PostAsync(pid);
        var sale = await e.Draft(sellQty, price);
        await e.Sales.PostAsync(sale, new PostSalesOptions());
        e.Ctx.ChangeTracker.Clear();
        return (e, sale);
    }

    private static async Task<(long StockValue, long Cogs)> MeasureAsync(SalesPostingTests.Env e)
    {
        e.Ctx.ChangeTracker.Clear();
        var stock = new StockRepository(e.Ctx);
        var position = StockLedger.Replay(await stock.GetMovementsAsync(e.Product, e.Warehouse));
        var cogs = (await e.Ctx.StockMovements
                .Where(m => m.MovementType == StockMovementType.SaleIssue).ToListAsync())
            .Sum(m => -(m.CostAmount?.Piastres ?? 0));
        position.RawValue.ShouldBeGreaterThanOrEqualTo(0, "the Replay zero-clamp must never absorb a negative on a stamped stream");
        return (position.StockValue.Piastres, cogs);
    }

    [Fact]
    public async Task Half_piastre_average_sold_in_full_books_the_whole_pool_value()
    {
        // 2000 units at a 1.505 input cost: purchase stores 151 per unit, pool 302000; the sale must book exactly the pool.
        var (e, _) = await SeedPoolAsync(2000m, 1.505m, 2000m, 200m); await using var _e = e;
        var (stockValue, cogs) = await MeasureAsync(e);
        cogs.ShouldBe(302000);
        stockValue.ShouldBe(0);
        var issue = await e.Ctx.StockMovements.SingleAsync(m => m.MovementType == StockMovementType.SaleIssue);
        issue.CostAmount!.Value.Piastres.ShouldBe(-302000);
        issue.UnitCost!.Value.Piastres.ShouldBe(151); // display rounding only, never multiplied back
    }

    [Fact]
    public async Task Repeated_whole_issues_close_the_pool_exactly()
    {
        var (e, _) = await SeedPoolAsync(3m, 10m, 1m, 20m); await using var _e = e;
        for (var i = 0; i < 2; i++)
        {
            var sale = await e.Draft(1m, 20m);
            await e.Sales.PostAsync(sale, new PostSalesOptions());
        }
        var (stockValue, cogs) = await MeasureAsync(e);
        cogs.ShouldBe(3000);
        stockValue.ShouldBe(0);
    }

    [Fact]
    public async Task Non_dividing_pool_partial_issue_charges_a_single_rounded_share()
    {
        // 7 units / 10000 piastres; issuing 3 charges unit cost 1429 x 7 = 10003 pool, round(3 x 10003 / 7) = 4287 once.
        var (e, _) = await SeedPoolAsync(7m, 100m / 7m, 3m, 2000m); await using var _e = e;
        var (stockValue, cogs) = await MeasureAsync(e);
        cogs.ShouldBe(4287);
        stockValue.ShouldBe(10003 - 4287);
    }

    [Fact]
    public async Task Legacy_rows_without_a_stamp_keep_the_old_path_and_new_rows_stay_exact()
    {
        var (e, _) = await SeedPoolAsync(2m, 10m, 1m, 20m); await using var _e = e;
        await e.Ctx.Database.ExecuteSqlInterpolatedAsync($"UPDATE StockMovements SET CostAmount=NULL");
        e.Ctx.ChangeTracker.Clear();
        (await MeasureAsync(e)).StockValue.ShouldBe(1000); // 2000 in, 1000 out by the legacy average path
        var sale = await e.Draft(1m, 20m);
        await e.Sales.PostAsync(sale, new PostSalesOptions());
        var (stockValue, cogs) = await MeasureAsync(e);
        cogs.ShouldBe(1000); // the legacy issue has no stamp; only the new issue is stamped
        stockValue.ShouldBe(0);
    }

    [Fact]
    public async Task Transfer_moves_the_identical_value_and_total_value_is_preserved()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var sup = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        var pid = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            new DateOnly(2026, 11, 27), sup, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 7m, 100m / 7m)]));
        await e.Purchase.PostAsync(pid);
        var target = await e.Catalog.CreateWarehouseAsync("فرعي");
        var transfers = new WarehouseTransferService(new StockTransferRepository(e.Ctx), new StockRepository(e.Ctx),
            new CatalogRepository(e.Ctx), new SettingsRepository(e.Ctx), new DocumentSequenceRepository(e.Ctx),
            new UnitOfWork(e.Ctx), new FixedClock(DateTime.UtcNow));
        await transfers.TransferAsync(new DateOnly(2026, 11, 28), e.Warehouse, target,
            [new StockTransferLineInput(e.Product, 3m)]);
        e.Ctx.ChangeTracker.Clear();
        var rows = await e.Ctx.StockMovements.Where(m => m.SourceDocType == DocumentKind.StockTransfer).ToListAsync();
        var outRow = rows.Single(m => m.MovementType == StockMovementType.TransferOut);
        var inRow = rows.Single(m => m.MovementType == StockMovementType.TransferIn);
        outRow.CostAmount!.Value.Piastres.ShouldBe(-4287);
        inRow.CostAmount!.Value.Piastres.ShouldBe(4287);
        var stock = new StockRepository(e.Ctx);
        var source = StockLedger.Replay(await stock.GetMovementsAsync(e.Product, e.Warehouse));
        var destination = StockLedger.Replay(await stock.GetMovementsAsync(e.Product, target));
        destination.StockValue.Piastres.ShouldBe(4287);
        (source.StockValue.Piastres + destination.StockValue.Piastres).ShouldBe(10003);
    }

    [Fact]
    public async Task Fully_stamped_stream_never_goes_negative_and_ends_at_zero()
    {
        var (e, _) = await SeedPoolAsync(3m, 10m, 1m, 20m); await using var _e = e;
        for (var i = 0; i < 2; i++)
        {
            var sale = await e.Draft(1m, 20m);
            await e.Sales.PostAsync(sale, new PostSalesOptions());
        }
        e.Ctx.ChangeTracker.Clear();
        var movements = await e.Ctx.StockMovements
            .Where(m => m.ProductId == e.Product)
            .OrderBy(m => m.Date).ThenBy(m => m.CreatedAt).ToListAsync();
        movements.ShouldAllBe(m => m.CostAmount != null);
        long value = 0;
        foreach (var m in movements)
        {
            value += m.CostAmount!.Value.Piastres;
            value.ShouldBeGreaterThanOrEqualTo(0, "a fully stamped stream must never need the zero clamp");
        }
        value.ShouldBe(0);
    }
}
