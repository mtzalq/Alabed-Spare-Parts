// SUPERVISOR GATE TESTS (conservation candidate, PO-58) - adversarial first-hand checks beyond the
// backend's own ConservationTests: randomized streams, fractional qty, tiny pools, return-at-exhaustion,
// void symmetry, concurrency characterization, unknown-cost fallback stamping.
using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Stock;
using Alabed.Domain.Services;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;
using Xunit.Abstractions;

namespace Alabed.Infrastructure.Tests;

public class ScratchConservationGateTests(ITestOutputHelper output)
{
    static async Task<long> PoolValue(SalesPostingTests.Env e, Guid warehouse)
    {
        e.Ctx.ChangeTracker.Clear();
        var stock = new StockRepository(e.Ctx);
        return StockLedger.Replay(await stock.GetMovementsAsync(e.Product, warehouse)).StockValue.Piastres;
    }

    static async Task<(long qty, long value)> RawPool(SalesPostingTests.Env e, Guid warehouse)
    {
        e.Ctx.ChangeTracker.Clear();
        var p = StockLedger.Replay(await new StockRepository(e.Ctx).GetMovementsAsync(e.Product, warehouse));
        return (p.QuantityOnHand.Thousandths, p.StockValue.Piastres);
    }

    static async Task AssertInvariant(SalesPostingTests.Env e, Guid warehouse, string where)
    {
        e.Ctx.ChangeTracker.Clear();
        var moves = (await new StockRepository(e.Ctx).GetMovementsAsync(e.Product, warehouse))
            .OrderBy(m => m.Date).ThenBy(m => m.CreatedAt).ToList();
        long stampedSum = 0; var allStamped = true;
        foreach (var m in moves)
        {
            if (m.CostAmount is { } c) stampedSum += c.Piastres;
            else allStamped = false;
        }
        var replayed = StockLedger.Replay(moves).StockValue.Piastres;
        if (allStamped)
        {
            stampedSum.ShouldBe(replayed, $"{where}: replay value must equal the sum of stamps");
            stampedSum.ShouldBeGreaterThanOrEqualTo(0);
        }
    }

    // G1: randomized mixed stream over two warehouses - purchases, partial sales, sale voids, transfers.
    [Fact]
    public async Task G1_Randomized_mixed_stream_conserves_exactly_and_closes_at_zero()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var rnd = new Random(20261130);
        var sup = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        var wh2 = await e.Catalog.CreateWarehouseAsync("فرعي");
        var transfers = new WarehouseTransferService(new StockTransferRepository(e.Ctx), new StockRepository(e.Ctx),
            new CatalogRepository(e.Ctx), new SettingsRepository(e.Ctx), new DocumentSequenceRepository(e.Ctx),
            new UnitOfWork(e.Ctx), new FixedClock(DateTime.UtcNow));
        var postedSales = new List<Guid>();
        long purchased = 0;
        var whs = new[] { e.Warehouse, wh2 };

        for (var step = 0; step < 40; step++)
        {
            var op = rnd.Next(5);
            if (op == 0 || step == 0)
            {
                var qty = rnd.Next(1, 40); var price = rnd.Next(1, 4000) / 100m + 0.005m;
                var pid = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
                    new DateOnly(2026, 11, 27), sup, null, e.Warehouse, null, null,
                    [new InvoiceLineInput(e.Product, e.ProductUnit, qty, price)]));
                await e.Purchase.PostAsync(pid);
                e.Ctx.ChangeTracker.Clear();
                purchased += (await e.Ctx.StockMovements.Where(m => m.SourceDocId == pid && m.MovementType == StockMovementType.PurchaseReceipt).SingleAsync()).CostAmount!.Value.Piastres;
            }
            else if (op == 1)
            {
                var (qty, _) = await RawPool(e, e.Warehouse);
                if (qty <= 0) continue;
                var sellTh = rnd.Next(1, (int)Math.Min(qty, 30_000) + 1);
                var sale = await e.Draft(sellTh / 1000m, 9999m);
                await e.Sales.PostAsync(sale, new PostSalesOptions());
                postedSales.Add(sale);
            }
            else if (op == 2 && postedSales.Count > 0)
            {
                var victim = postedSales[rnd.Next(postedSales.Count)];
                try { await e.Sales.VoidAsync(victim, "غلط"); postedSales.Remove(victim); } catch (DomainException) { }
            }
            else if (op == 3)
            {
                var (qty, _) = await RawPool(e, e.Warehouse);
                if (qty <= 0) continue;
                var moveTh = rnd.Next(1, (int)Math.Min(qty, 20_000) + 1);
                await transfers.TransferAsync(new DateOnly(2026, 11, 28), e.Warehouse, wh2,
                    [new StockTransferLineInput(e.Product, moveTh / 1000m)]);
            }
            else
            {
                var (qty, _) = await RawPool(e, wh2);
                if (qty <= 0) continue;
                var backTh = rnd.Next(1, (int)Math.Min(qty, 20_000) + 1);
                await transfers.TransferAsync(new DateOnly(2026, 11, 28), wh2, e.Warehouse,
                    [new StockTransferLineInput(e.Product, backTh / 1000m)]);
            }
            foreach (var w in whs) await AssertInvariant(e, w, $"step {step} op {op}");
        }

        // Drain both warehouses completely.
        foreach (var w in whs)
        {
            var (qty, _) = await RawPool(e, w);
            if (qty <= 0) continue;
            if (w != e.Warehouse)
                await transfers.TransferAsync(new DateOnly(2026, 11, 29), wh2, e.Warehouse, [new StockTransferLineInput(e.Product, qty / 1000m)]);
        }
        var (finalQty, _) = await RawPool(e, e.Warehouse);
        if (finalQty > 0)
        {
            var drain = await e.Draft(finalQty / 1000m, 9999m);
            await e.Sales.PostAsync(drain, new PostSalesOptions());
        }
        var (qEnd, vEnd) = await RawPool(e, e.Warehouse);
        var (q2End, v2End) = await RawPool(e, wh2);
        output.WriteLine($"end: wh1 {qEnd}th/{vEnd}p, wh2 {q2End}th/{v2End}p, purchased {purchased}p");
        qEnd.ShouldBe(0); vEnd.ShouldBe(0); q2End.ShouldBe(0); v2End.ShouldBe(0);
    }

    // G2: fractional quantities (thousandths) close exactly.
    [Fact]
    public async Task G2_Fractional_quantities_close_exactly()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var sup = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        var pid = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            new DateOnly(2026, 11, 27), sup, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 2.5m, 3.337m)]));
        await e.Purchase.PostAsync(pid);
        foreach (var q in new[] { 0.333m, 0.5m, 1.667m })
        {
            var s = await e.Draft(q, 99m);
            await e.Sales.PostAsync(s, new PostSalesOptions());
            await AssertInvariant(e, e.Warehouse, $"after sale {q}");
        }
        var (qEnd, vEnd) = await RawPool(e, e.Warehouse);
        qEnd.ShouldBe(0); vEnd.ShouldBe(0);
    }

    // G3: tiny pool (1 piastre) - clamp characterization, never negative, closes at zero.
    [Fact]
    public async Task G3_Tiny_pool_clamps_and_closes_exactly()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var sup = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        var pid = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            new DateOnly(2026, 11, 27), sup, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 1m, 0.01m)]));   // pool = 1 piastre
        await e.Purchase.PostAsync(pid);
        var s1 = await e.Draft(0.4m, 99m);
        await e.Sales.PostAsync(s1, new PostSalesOptions());
        var issue1 = await e.Ctx.StockMovements.Where(m => m.MovementType == StockMovementType.SaleIssue).SingleAsync();
        output.WriteLine($"0.4 of a 1-piastre unit stamps {issue1.CostAmount!.Value.Piastres}p");
        var s2 = await e.Draft(0.6m, 99m);
        await e.Sales.PostAsync(s2, new PostSalesOptions());
        var (qEnd, vEnd) = await RawPool(e, e.Warehouse);
        qEnd.ShouldBe(0); vEnd.ShouldBe(0);
    }

    // G4: purchase return as the last draw takes the exact remainder (pooled semantics in this tree).
    [Fact]
    public async Task G4_Purchase_return_at_exhaustion_takes_the_exact_remainder()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var sup = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        var p1 = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            new DateOnly(2026, 11, 27), sup, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 7m, 100m / 7m)]));   // pool 10003
        await e.Purchase.PostAsync(p1);
        var p2 = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            new DateOnly(2026, 11, 27), sup, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 3m, 10m)]));         // pool 13003
        await e.Purchase.PostAsync(p2);
        var sale = await e.Draft(4m, 99m);
        await e.Sales.PostAsync(sale, new PostSalesOptions());
        var (qMid, vMid) = await RawPool(e, e.Warehouse);
        output.WriteLine($"after sale: {qMid}th / {vMid}p");
        // Return everything left against the first invoice (v37-line return: pooled stamp expected).
        e.Ctx.ChangeTracker.Clear();
        var srcLine = (await e.Ctx.PurchaseInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == p1)).Lines.Single();
        var returns = new PurchaseReturnService(new PurchaseReturnRepository(e.Ctx), new PurchaseInvoiceRepository(e.Ctx),
            new CatalogRepository(e.Ctx), new StockRepository(e.Ctx), new DocumentSequenceRepository(e.Ctx),
            new PartyPaymentRepository(e.Ctx), new SettingsRepository(e.Ctx), new UnitOfWork(e.Ctx), new FixedClock(DateTime.UtcNow));
        var rid = await returns.CreateDraftAsync(new CreatePurchaseReturnInput(new DateOnly(2026, 11, 28), sup, null, p1, null,
            [new SalesReturnLineInput(srcLine.Id, e.Product, e.ProductUnit, qMid / 1000m, null)]));
        await returns.PostAsync(rid, new PostReturnOptions(Alabed.Domain.Entities.Returns.RefundMethod.CreditBalance, "مرتجع"));
        var (qEnd, vEnd) = await RawPool(e, e.Warehouse);
        output.WriteLine($"after full return: {qEnd}th / {vEnd}p");
        qEnd.ShouldBe(0); vEnd.ShouldBe(0);
    }

    // G5: void symmetry - a voided sale must restore the exact stamped value, not unitCost x qty.
    [Fact]
    public async Task G5_Void_restores_exactly_the_stamped_value()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var sup = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        var p1 = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            new DateOnly(2026, 11, 27), sup, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 7m, 100m / 7m)]));
        await e.Purchase.PostAsync(p1);
        var p2 = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            new DateOnly(2026, 11, 27), sup, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 3m, 10m)]));
        await e.Purchase.PostAsync(p2);                                      // pool 13003 / 10 units
        var before = await PoolValue(e, e.Warehouse);
        var sale = await e.Draft(3m, 99m);
        await e.Sales.PostAsync(sale, new PostSalesOptions());
        var issue = await e.Ctx.StockMovements.Where(m => m.MovementType == StockMovementType.SaleIssue).SingleAsync();
        output.WriteLine($"stamp {issue.CostAmount!.Value.Piastres}p, display unit {issue.UnitCost!.Value.Piastres}p");
        await e.Sales.VoidAsync(sale, "العميل غيّر رأيه");
        var after = await PoolValue(e, e.Warehouse);
        output.WriteLine($"pool before {before}p, after void {after}p, delta {after - before}p");
        after.ShouldBe(before);   // a leak here means void/resale cycles drift the pool
    }

    // G7: unknown-cost pool (PO-10) with a fallback price - the stated rule says NO stamp; verify.
    [Fact]
    public async Task G7_Unknown_cost_pool_sale_stamp_behavior()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var stock = new StockRepository(e.Ctx);
        await stock.AddMovementAsync(new StockMovement(e.Product, e.Warehouse, null,
            Quantity.FromUnits(5), null, StockMovementType.OpeningBalance, DocumentKind.OpeningBalance,
            Guid.NewGuid(), DateTime.UtcNow, DateTime.UtcNow));   // unknown-cost units
        var sup = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        var pid = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            new DateOnly(2026, 11, 27), sup, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 5m, 10m)]));   // costed units too -> pool flagged unknown
        await e.Purchase.PostAsync(pid);
        var sale = await e.Draft(2m, 99m);
        await e.Sales.PostAsync(sale, new PostSalesOptions());
        e.Ctx.ChangeTracker.Clear();
        var issue = await e.Ctx.StockMovements.Where(m => m.MovementType == StockMovementType.SaleIssue).SingleAsync();
        output.WriteLine($"unknown-pool sale: CostAmount={(issue.CostAmount?.Piastres.ToString() ?? "NULL")}, UnitCost={(issue.UnitCost?.Piastres.ToString() ?? "NULL")}, CostUnknown flag={issue.CostUnknown}");
        var pos = StockLedger.Replay(await stock.GetMovementsAsync(e.Product, e.Warehouse));
        output.WriteLine($"pool after: qty {pos.QuantityOnHand.Thousandths}th, value {pos.StockValue.Piastres}p, costUnknown={pos.CostUnknown}");
    }
}


public class ScratchConservationGateTests2(ITestOutputHelper output)
{
    // G8: UNLINKED purchase return (no source invoice) at exhaustion - pool-share stamp, exact close.
    [Fact]
    public async Task G8_Unlinked_return_at_exhaustion_closes_exactly()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var sup = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        var p1 = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            new DateOnly(2026, 11, 27), sup, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 7m, 100m / 7m)]));
        await e.Purchase.PostAsync(p1);
        var sale = await e.Draft(3m, 99m);
        await e.Sales.PostAsync(sale, new PostSalesOptions());
        e.Ctx.ChangeTracker.Clear();
        var stock = new StockRepository(e.Ctx);
        var pos = StockLedger.Replay(await stock.GetMovementsAsync(e.Product, e.Warehouse));
        output.WriteLine($"before return: {pos.QuantityOnHand.Thousandths}th / {pos.StockValue.Piastres}p");
        var returns = new PurchaseReturnService(new PurchaseReturnRepository(e.Ctx), new PurchaseInvoiceRepository(e.Ctx),
            new CatalogRepository(e.Ctx), new StockRepository(e.Ctx), new DocumentSequenceRepository(e.Ctx),
            new PartyPaymentRepository(e.Ctx), new SettingsRepository(e.Ctx), new UnitOfWork(e.Ctx), new FixedClock(DateTime.UtcNow));
        var rid = await returns.CreateDraftAsync(new CreatePurchaseReturnInput(new DateOnly(2026, 11, 28), sup, e.Warehouse, null, null,
            [new SalesReturnLineInput(null, e.Product, e.ProductUnit, pos.QuantityOnHand.Thousandths / 1000m, 20m)]));   // manual price deliberately different from pool avg 1429
        await returns.PostAsync(rid, new PostReturnOptions(Alabed.Domain.Entities.Returns.RefundMethod.CreditBalance, "مرتجع"));
        e.Ctx.ChangeTracker.Clear();
        var end = StockLedger.Replay(await stock.GetMovementsAsync(e.Product, e.Warehouse));
        output.WriteLine($"after unlinked full return: {end.QuantityOnHand.Thousandths}th / {end.StockValue.Piastres}p");
        e.Ctx.ChangeTracker.Clear();
        var issue = await e.Ctx.StockMovements.Where(m => m.MovementType == StockMovementType.PurchaseReturnIssue).SingleAsync();
        output.WriteLine($"unlinked return stamp: {(issue.CostAmount?.Piastres.ToString() ?? "NULL")}p (pool remainder was 5716p; manual price 20/unit would be 8000p)");
        end.QuantityOnHand.Thousandths.ShouldBe(0);
        end.StockValue.Piastres.ShouldBe(0);
    }
}
