using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Returns;
using Alabed.Domain.Entities.Stock;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>
/// v36d review: purchase-side return cost attribution. The supervisor's scratch proof is flaky
/// (4/10 red) because the receipt movements share timestamps and LastOrDefault is order-dependent;
/// these cases force a deterministic order and pin the correct attribution. Receipt valuation
/// (after discounts/charges) is what stock carried, not the line display price.
/// </summary>
public class PurchaseReturnCostExtraTests
{
    private static PurchaseReturnService Svc(SalesPostingTests.Env e) => new(
        new PurchaseReturnRepository(e.Ctx), new PurchaseInvoiceRepository(e.Ctx), new CatalogRepository(e.Ctx),
        new StockRepository(e.Ctx), new DocumentSequenceRepository(e.Ctx), new PartyPaymentRepository(e.Ctx),
        new SettingsRepository(e.Ctx), new UnitOfWork(e.Ctx), new FixedClock(DateTime.UtcNow));

    private static async Task<(SalesPostingTests.Env e, Guid Invoice, Guid LineA, Guid LineB)> TwoLinePurchase()
    {
        var e = await SalesPostingTests.Env.CreateAsync(true);
        var sup = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        var pid = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            new DateOnly(2026, 11, 27), sup, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 2m, 10m),
             new InvoiceLineInput(e.Product, e.ProductUnit, 3m, 20m)]));
        await e.Purchase.PostAsync(pid);
        var lines = (await e.Ctx.PurchaseInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == pid)).Lines;
        // Deterministic receipt order: line B's receipt is unambiguously the LATER movement.
        var receipts = await e.Ctx.StockMovements.Where(m => m.MovementType == StockMovementType.PurchaseReceipt && m.SourceDocId == pid).ToListAsync();
        await e.Ctx.Database.ExecuteSqlRawAsync("UPDATE StockMovements SET CreatedAt = '2026-11-27T10:00:00' WHERE Id = {0}", receipts.Single(m => m.BaseQuantity.ToUnits() == 2m).Id);
        await e.Ctx.Database.ExecuteSqlRawAsync("UPDATE StockMovements SET CreatedAt = '2026-11-27T11:00:00' WHERE Id = {0}", receipts.Single(m => m.BaseQuantity.ToUnits() == 3m).Id);
        e.Ctx.ChangeTracker.Clear();
        return (e, pid, lines.Single(l => l.Quantity.ToUnits() == 2m).Id, lines.Single(l => l.Quantity.ToUnits() == 3m).Id);
    }

    private static async Task<long?> ReturnAndGetIssueCost(SalesPostingTests.Env e, Guid invoice, Guid line, decimal qty)
    {
        var sup = (await e.Ctx.PurchaseInvoices.SingleAsync(i => i.Id == invoice)).SupplierId!.Value;
        var svc = Svc(e);
        var rid = await svc.CreateDraftAsync(new CreatePurchaseReturnInput(new DateOnly(2026, 11, 30), sup, e.Warehouse, invoice, null,
            [new SalesReturnLineInput(line, e.Product, e.ProductUnit, qty, null)]));
        await svc.PostAsync(rid, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع"));
        e.Ctx.ChangeTracker.Clear();
        var issue = await e.Ctx.StockMovements.SingleAsync(m => m.MovementType == StockMovementType.PurchaseReturnIssue && m.SourceDocId == rid);
        return issue.UnitCost?.Piastres;
    }

    [Fact]
    public async Task Return_of_the_first_line_leaves_stock_at_its_own_cost_not_the_later_receipts()
    {
        var (e, pid, lineA, _) = await TwoLinePurchase(); await using var _e = e;
        (await ReturnAndGetIssueCost(e, pid, lineA, 2m)).ShouldBe(1000,
            "line A went in at 10.00; line B's later 20.00 receipt must not set the return cost");
    }

    [Fact]
    public async Task Return_of_the_second_line_leaves_stock_at_its_own_cost()
    {
        var (e, pid, _, lineB) = await TwoLinePurchase(); await using var _e = e;
        (await ReturnAndGetIssueCost(e, pid, lineB, 3m)).ShouldBe(2000);
    }

    [Fact]
    public async Task Return_cost_is_the_receipt_valuation_not_the_line_display_price()
    {
        // Invoice-level discounts/charges make the receipt movement cost differ from the line price;
        // simulated by crafting the receipt at 9.00 against a 10.00 line.
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var sup = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        var pid = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            new DateOnly(2026, 11, 27), sup, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 2m, 10m)]));
        await e.Purchase.PostAsync(pid);
        await e.Ctx.Database.ExecuteSqlRawAsync(
            "UPDATE StockMovements SET UnitCost = 900 WHERE MovementType = {0} AND SourceDocId = {1}", (int)StockMovementType.PurchaseReceipt, pid);
        e.Ctx.ChangeTracker.Clear();
        var line = (await e.Ctx.PurchaseInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == pid)).Lines.Single().Id;
        (await ReturnAndGetIssueCost(e, pid, line, 2m)).ShouldBe(900,
            "stock came in valued at 9.00 after discount apportionment; the return must not revalue it to the 10.00 display price");
    }

    [Fact]
    public async Task Legacy_receipt_with_unknown_cost_stays_unstamped_and_flagged()
    {
        // Legacy shape: receipt movement with NULL UnitCost. The purchase line's own cost is the
        // provable valuation for purchases (receipts are written from lines at posting).
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var sup = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        var pid = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            new DateOnly(2026, 11, 27), sup, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 2m, 10m)]));
        await e.Purchase.PostAsync(pid);
        await e.Ctx.Database.ExecuteSqlRawAsync(
            "UPDATE StockMovements SET UnitCost = NULL WHERE MovementType = {0} AND SourceDocId = {1}", (int)StockMovementType.PurchaseReceipt, pid);
        e.Ctx.ChangeTracker.Clear();
        var line = (await e.Ctx.PurchaseInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == pid)).Lines.Single().Id;
        (await ReturnAndGetIssueCost(e, pid, line, 2m)).ShouldBeNull(
            "unknown-cost legacy receipt: no source-price fallback; null stamp, flagged unknown");
        var issue = await e.Ctx.StockMovements.SingleAsync(m => m.MovementType == StockMovementType.PurchaseReturnIssue);
        issue.CostAmount.ShouldBeNull();
        issue.CostUnknown.ShouldBeTrue();
    }
}
