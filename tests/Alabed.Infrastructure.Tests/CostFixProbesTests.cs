using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Returns;
using Alabed.Domain.Entities.Stock;
using Alabed.Domain.Services;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>
/// Stage 4 of the inspection report: verify the decided inventory-cost fixes ON THE NUMBERS, not on the
/// promise. These probes take each decided fix one step further than StockCostDefectsTests does, into the
/// figure the owner actually sees: the sale's cost of goods sold, the value left in the pool, the purchase
/// return's credit against the value it takes out, and the weighted average after a void or a typed surplus.
/// </summary>
public class CostFixProbesTests
{
    private sealed record Env(
        AlabedDbContext Ctx, CatalogService Catalog, SalesInvoiceService Sales,
        PurchaseInvoiceService Purchase, PurchaseReturnService PurchaseReturns,
        ReportsService Reports, StockCountService StockCounts,
        Guid Warehouse, Guid Unit, Guid Customer, Guid Supplier, Guid Product, Guid ProductUnit, FixedClock Clock);

    private static async Task<Env> CreateAsync()
    {
        var conn = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        var c = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(conn).Options);
        await c.Database.EnsureCreatedAsync();
        var clock = new FixedClock(new DateTime(2026, 11, 27, 10, 0, 0, DateTimeKind.Utc));
        ICatalogRepository cat = new CatalogRepository(c);
        ISettingsRepository set = new SettingsRepository(c);
        IUnitOfWork uow = new UnitOfWork(c);
        var seq = new DocumentSequenceRepository(c);
        var sales = new SalesInvoiceRepository(c);
        var pur = new PurchaseInvoiceRepository(c);
        var pays = new PartyPaymentRepository(c);
        var stock = new StockRepository(c);
        var catalog = new CatalogService(cat, uow);
        var settings = new SettingsService(set, uow);
        await settings.SetTrackInventoryAsync(true);
        var salesSvc = new SalesInvoiceService(sales, pur, cat, stock, seq, pays, set, uow, clock);
        var purSvc = new PurchaseInvoiceService(pur, cat, stock, seq, set, uow, clock);
        var purRetSvc = new PurchaseReturnService(new PurchaseReturnRepository(c), pur, cat, stock, seq, pays, set, uow, clock);
        var reports = new ReportsService(cat, sales, pur, pays,
            new ExpenseRepository(c), new ChequeRepository(c), stock,
            new PartyLedgerService(cat, sales, pur, pays));
        var stockCounts = new StockCountService(new StockCountRepository(c), stock, seq, uow, clock);

        var wh = await catalog.CreateWarehouseAsync("الرئيسي");
        var unit = await catalog.CreateUnitAsync("قطعة");
        var customer = await catalog.CreatePartyAsync("C1", "عميل", PartyType.Customer);
        var supplier = await catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        var prod = await catalog.CreateProductAsync("P1", "بلية", unit);
        var pu = (await cat.GetProductWithUnitsAsync(prod))!.Units.First().Id;

        return new Env(c, catalog, salesSvc, purSvc, purRetSvc, reports, stockCounts,
            wh, unit, customer, supplier, prod, pu, clock);
    }

    private static async Task<Guid> BuyAsync(Env e, DateOnly date, decimal qty, decimal cost,
        decimal otherCharges = 0m, decimal headerDiscountAmount = 0m)
    {
        var id = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            date, e.Supplier, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, qty, cost)],
            OtherCharges: otherCharges,
            InvoiceDiscountKind: headerDiscountAmount > 0 ? DiscountKind.Amount : DiscountKind.None,
            InvoiceDiscountValue: headerDiscountAmount));
        await e.Purchase.PostAsync(id);
        return id;
    }

    private static async Task SellAsync(Env e, DateOnly date, decimal qty, decimal price)
    {
        var id = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            date, e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, qty, price)]));
        await e.Sales.PostAsync(id, new PostSalesOptions());
    }

    private static async Task<(StockLedger.StockPosition Pos, IReadOnlyList<StockMovement> Ms)> PoolAsync(Env e)
    {
        e.Ctx.ChangeTracker.Clear();
        var ms = (await new StockRepository(e.Ctx).GetMovementsAsync(e.Product, e.Warehouse))
            .OrderBy(m => m.Date).ThenBy(m => m.CreatedAt).ToList();
        return (StockLedger.Replay(ms), ms);
    }

    [Fact]
    public async Task Freight_and_header_discount_reach_the_cost_the_sale_is_charged_at()
    {
        var e = await CreateAsync();
        // 10 x 60.00 = 600.00, less 100.00 header discount, plus 50.00 shipping = 550.00 in stock (55.00 a unit).
        await BuyAsync(e, new DateOnly(2026, 11, 1), qty: 10m, cost: 60m, otherCharges: 50m, headerDiscountAmount: 100m);
        var (afterBuy, _) = await PoolAsync(e);
        afterBuy.StockValue.Piastres.ShouldBe(55000);
        afterBuy.AverageCost!.Value.Piastres.ShouldBe(5500);

        await SellAsync(e, new DateOnly(2026, 11, 2), qty: 2m, price: 100m);
        var (afterSale, ms) = await PoolAsync(e);
        var issue = ms.Single(m => m.MovementType == StockMovementType.SaleIssue);
        issue.CostAmount!.Value.Piastres.ShouldBe(-11000);   // 2 x 55.00, shipping and the discount included
        afterSale.StockValue.Piastres.ShouldBe(44000);       // 8 units left, same unit cost
        var statement = await e.Reports.GetIncomeStatementAsync(new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 2));
        statement.CostOfGoodsSold.Piastres.ShouldBe(11000);
        statement.NetProfit.Piastres.ShouldBe(20000 - 11000);
    }

    [Fact]
    public async Task A_purchase_return_leaves_at_the_same_cost_the_goods_came_in_at()
    {
        var e = await CreateAsync();
        var invoice = await BuyAsync(e, new DateOnly(2026, 11, 1), qty: 10m, cost: 60m,
            otherCharges: 50m, headerDiscountAmount: 100m);   // 55.00 a unit
        e.Ctx.ChangeTracker.Clear();
        var line = (await new PurchaseInvoiceRepository(e.Ctx).GetWithLinesAsync(invoice))!.Lines.Single();

        var returnId = await e.PurchaseReturns.CreateDraftAsync(new CreatePurchaseReturnInput(
            new DateOnly(2026, 11, 5), e.Supplier, e.Warehouse, invoice, null,
            [new SalesReturnLineInput(line.Id, e.Product, e.ProductUnit, 2m, null)]));
        await e.PurchaseReturns.PostAsync(returnId, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع مورد"));

        var (pos, ms) = await PoolAsync(e);
        var issue = ms.Single(m => m.MovementType == StockMovementType.PurchaseReturnIssue);
        issue.CostAmount!.Value.Piastres.ShouldBe(-11000);    // the value the two units brought in, not the invoice price
        pos.StockValue.Piastres.ShouldBe(44000);              // 550.00 - 110.00
        pos.QuantityOnHand.Thousandths.ShouldBe(8000);

        e.Ctx.ChangeTracker.Clear();
        var ret = (await new PurchaseReturnRepository(e.Ctx).GetWithLinesAsync(returnId))!;
        // Whatever the supplier is credited, the stored variance is exactly credit minus the value taken out.
        (ret.Total.Piastres - 11000).ShouldBe(ret.ValuationVariance.Piastres);
        (await e.PurchaseReturns.GetValuationVarianceNoteAsync(returnId)).ShouldNotBeNull();
    }

    [Fact]
    public async Task Voiding_a_purchase_leaves_no_old_price_behind_for_the_next_one()
    {
        var e = await CreateAsync();
        var first = await BuyAsync(e, new DateOnly(2026, 11, 1), qty: 10m, cost: 10m);
        await e.Purchase.VoidAsync(first, "سعر غلط");
        var (afterVoid, _) = await PoolAsync(e);
        (afterVoid.QuantityOnHand.Thousandths, afterVoid.RawValue).ShouldBe((0L, 0L));
        afterVoid.CostUnknown.ShouldBeFalse();

        await BuyAsync(e, new DateOnly(2026, 11, 3), qty: 5m, cost: 12m);
        var (afterBuy, _) = await PoolAsync(e);
        afterBuy.AverageCost!.Value.Piastres.ShouldBe(1200);   // not pulled back towards the voided 10.00

        await SellAsync(e, new DateOnly(2026, 11, 4), qty: 1m, price: 20m);
        var (_, ms) = await PoolAsync(e);
        ms.Single(m => m.MovementType == StockMovementType.SaleIssue).CostAmount!.Value.Piastres.ShouldBe(-1200);
    }

    [Fact]
    public async Task A_count_deficit_takes_its_value_out_of_the_pool_and_the_next_sale_follows()
    {
        var e = await CreateAsync();
        await BuyAsync(e, new DateOnly(2026, 11, 1), qty: 10m, cost: 10m);
        var session = await e.StockCounts.CreateSessionAsync(new DateOnly(2026, 11, 20), e.Warehouse);
        await e.StockCounts.SetCountAsync(session, e.Product, 8m);   // two units missing
        await e.StockCounts.ApproveAsync(session);

        var (afterCount, ms) = await PoolAsync(e);
        var adjustment = ms.Single(m => m.MovementType == StockMovementType.StockAdjustment);
        adjustment.CostAmount!.Value.Piastres.ShouldBe(-2000);
        adjustment.CostUnknown.ShouldBeFalse();
        adjustment.BusinessDate.ShouldBe(new DateOnly(2026, 11, 20));
        (afterCount.QuantityOnHand.Thousandths, afterCount.StockValue.Piastres).ShouldBe((8000L, 8000L));   // 8 x 10.00

        await SellAsync(e, new DateOnly(2026, 11, 25), qty: 2m, price: 20m);
        var (afterSale, saleMs) = await PoolAsync(e);
        saleMs.Single(m => m.MovementType == StockMovementType.SaleIssue).CostAmount!.Value.Piastres.ShouldBe(-2000);
        (afterSale.QuantityOnHand.Thousandths, afterSale.StockValue.Piastres).ShouldBe((6000L, 6000L));   // 6 x 10.00
    }

    [Fact]
    public async Task The_screen_can_find_out_which_surplus_lines_need_a_typed_cost()
    {
        var e = await CreateAsync();
        // One product with a known pool average (prices itself) and one with nothing at all.
        await BuyAsync(e, new DateOnly(2026, 11, 1), qty: 10m, cost: 10m);
        var second = await e.Catalog.CreateProductAsync("P2", "صنف تاني", e.Unit);
        var secondUnit = (await new CatalogRepository(e.Ctx).GetProductWithUnitsAsync(second))!.Units.First().Id;

        var session = await e.StockCounts.CreateSessionAsync(new DateOnly(2026, 11, 20), e.Warehouse);
        await e.StockCounts.SetCountAsync(session, e.Product, 12m);       // +2 on a costed pool
        await e.StockCounts.SetCountAsync(session, second, 4m);           // +4 with no cost anywhere
        (await e.StockCounts.SurplusNeedingCostAsync(session)).ShouldBe([second]);

        // The query agrees with the approval: it refuses while that product has no cost.
        var refusal = await Should.ThrowAsync<DomainException>(() => e.StockCounts.ApproveAsync(session));
        refusal.Message.ShouldContain("تكلفة");

        await e.StockCounts.ApproveAsync(session, surplusUnitCosts: new Dictionary<Guid, decimal> { [second] = 3m });
        e.Ctx.ChangeTracker.Clear();
        var ms = (await new StockRepository(e.Ctx).ListAllMovementsAsync()).Where(m => m.MovementType == StockMovementType.StockAdjustment).ToList();
        ms.Count.ShouldBe(2);
        ms.Single(m => m.ProductId == second).CostAmount!.Value.Piastres.ShouldBe(1200);   // 4 x 3.00
    }

    [Fact]
    public async Task A_typed_surplus_cost_and_a_later_purchase_mix_into_the_real_average()
    {
        var e = await CreateAsync();
        var session = await e.StockCounts.CreateSessionAsync(new DateOnly(2026, 11, 20), e.Warehouse);
        await e.StockCounts.SetCountAsync(session, e.Product, 3m);
        await e.StockCounts.ApproveAsync(session, surplusUnitCosts: new Dictionary<Guid, decimal> { [e.Product] = 7m });

        var (afterCount, ms) = await PoolAsync(e);
        var adjustment = ms.Single(m => m.MovementType == StockMovementType.StockAdjustment);
        adjustment.CostUnknown.ShouldBeFalse();
        afterCount.StockValue.Piastres.ShouldBe(2100);        // 3 x 7.00, not 0.00 and not unknown

        await BuyAsync(e, new DateOnly(2026, 11, 22), qty: 3m, cost: 13m);
        var (afterBuy, _) = await PoolAsync(e);
        afterBuy.AverageCost!.Value.Piastres.ShouldBe(1000);  // (21.00 + 39.00) / 6
        afterBuy.CostUnknown.ShouldBeFalse();

        await SellAsync(e, new DateOnly(2026, 11, 25), qty: 6m, price: 20m);
        var (afterSale, saleMs) = await PoolAsync(e);
        var issue = saleMs.Single(m => m.MovementType == StockMovementType.SaleIssue);
        issue.CostAmount!.Value.Piastres.ShouldBe(-6000);     // the item is not poisoned by the typed surplus
        issue.CostUnknown.ShouldBeFalse();
        (afterSale.QuantityOnHand.Thousandths, afterSale.StockValue.Piastres).ShouldBe((0L, 0L));
    }
}
