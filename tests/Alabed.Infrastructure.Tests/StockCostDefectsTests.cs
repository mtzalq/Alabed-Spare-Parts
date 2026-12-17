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

namespace Alabed.Infrastructure.Tests;

/// <summary>Inventory-cost defects A-D from the independent review: each test names the wrong number it used to give.</summary>
public class StockCostDefectsTests
{
    private sealed record Env(
        AlabedDbContext Ctx, CatalogService Catalog, SalesInvoiceService Sales,
        PurchaseInvoiceService Purchase, PaymentService Payments, ReportsService Reports,
        StockCountService StockCounts, Guid Warehouse, Guid Unit, Guid Customer, Guid Supplier,
        Guid Product, Guid ProductUnit, FixedClock Clock);

    private static async Task<Env> CreateAsync()
    {
        var conn = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        var c = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(conn).Options);
        await c.Database.EnsureCreatedAsync();
        var clock = new FixedClock(new DateTime(2026, 11, 27, 10, 0, 0, DateTimeKind.Utc));
        ICatalogRepository cat = new CatalogRepository(c); ISettingsRepository set = new SettingsRepository(c);
        IUnitOfWork uow = new UnitOfWork(c); var seq = new DocumentSequenceRepository(c);
        var sales = new SalesInvoiceRepository(c); var pur = new PurchaseInvoiceRepository(c);
        var pays = new PartyPaymentRepository(c); var stock = new StockRepository(c);
        var catalog = new CatalogService(cat, uow);
        var settings = new SettingsService(set, uow);
        await settings.SetTrackInventoryAsync(true);
        var salesSvc = new SalesInvoiceService(sales, pur, cat, stock, seq, pays, set, uow, clock);
        var purSvc = new PurchaseInvoiceService(pur, cat, stock, seq, set, uow, clock);
        var paySvc = new PaymentService(pays, sales, pur, seq, uow, clock);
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

        return new Env(c, catalog, salesSvc, purSvc, paySvc, reports, stockCounts,
            wh, unit, customer, supplier, prod, pu, clock);
    }

    private static async Task<Guid> SellAsync(Env e, DateOnly date, decimal price, DateOnly? dueDate = null, decimal qty = 1m)
    {
        var id = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            date, e.Customer, null, e.Warehouse, dueDate, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, qty, price)]));
        await e.Sales.PostAsync(id, new PostSalesOptions());
        return id;
    }

    private static async Task<Guid> BuyAsync(Env e, DateOnly date, decimal qty, decimal cost, DateOnly? dueDate = null)
    {
        var id = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            date, e.Supplier, null, e.Warehouse, dueDate, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, qty, cost)]));
        await e.Purchase.PostAsync(id);
        return id;
    }


    private static async Task<(StockLedger.StockPosition Pos, IReadOnlyList<StockMovement> Ms)> PoolAsync(Env e)
    {
        e.Ctx.ChangeTracker.Clear();
        var ms = (await new StockRepository(e.Ctx).GetMovementsAsync(e.Product, e.Warehouse)).OrderBy(m => m.Date).ThenBy(m => m.CreatedAt).ToList();
        return (StockLedger.Replay(ms), ms);
    }

    // ---------------- A ----------------
    [Fact]
    public async Task A_surplus_is_costed_at_the_pool_average_and_stock_value_and_cogs_agree()
    {
        var e = await CreateAsync();
        await BuyAsync(e, new DateOnly(2026, 11, 1), 10m, 60m);                       // purchases 600.00
        var s = await e.StockCounts.CreateSessionAsync(new DateOnly(2026, 11, 20), e.Warehouse);
        await e.StockCounts.SetCountAsync(s, e.Product, 11m);                          // surplus +1
        await e.StockCounts.ApproveAsync(s);
        var adj = (await PoolAsync(e)).Ms.Single(m => m.MovementType == StockMovementType.StockAdjustment);
        adj.CostAmount!.Value.Piastres.ShouldBe(6000);                                 // was: null cost
        adj.UnitCost!.Value.Piastres.ShouldBe(6000); adj.CostUnknown.ShouldBeFalse();
        await SellAsync(e, new DateOnly(2026, 11, 27), 100m, qty: 6m);
        await SellAsync(e, new DateOnly(2026, 11, 27), 100m, qty: 5m);
        var (pos, _) = await PoolAsync(e);
        pos.QuantityOnHand.Thousandths.ShouldBe(0); pos.StockValue.Piastres.ShouldBe(0); pos.CostUnknown.ShouldBeFalse();
        var inc = await e.Reports.GetIncomeStatementAsync(new DateOnly(2026, 11, 27), new DateOnly(2026, 11, 27));
        inc.CostOfGoodsSold.Piastres.ShouldBe(66000);                                             // 11 units x 60.00; value out == COGS
        var profit = await e.Reports.GetSalesAndProfitAsync(new DateOnly(2026, 11, 27), new DateOnly(2026, 11, 27));
        profit.ByItem.Single().Cost.Piastres.ShouldBe(66000);
        profit.ByItem.Single().CostUnknown.ShouldBeFalse();
    }

    [Fact]
    public async Task A_the_cost_unknown_latch_clears_when_the_pool_returns_to_zero()
    {
        var at = new DateTime(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc);
        Guid p = Guid.NewGuid(), w = Guid.NewGuid(), d = Guid.NewGuid();
        var ms = new List<StockMovement>
        {
            new(p, w, null, Quantity.FromUnits(1m), null, StockMovementType.PurchaseReceipt, DocumentKind.PurchaseInvoice, d, at, at),                 // unknown cost in
            new(p, w, null, Quantity.FromUnits(-1m), null, StockMovementType.SaleIssue, DocumentKind.SalesInvoice, d, at.AddMinutes(1), at.AddMinutes(1)), // out: pool empty
            new(p, w, null, Quantity.FromUnits(5m), Money.FromPounds(10m), StockMovementType.PurchaseReceipt, DocumentKind.PurchaseInvoice, d, at.AddMinutes(2), at.AddMinutes(2)),
        };
        var pos = StockLedger.Replay(ms);
        pos.CostUnknown.ShouldBeFalse();                       // was: true forever
        pos.AverageCost!.Value.Piastres.ShouldBe(1000);
        // while the unknown unit is still there the flag stays
        StockLedger.Replay(ms.Take(1)).CostUnknown.ShouldBeTrue();
    }

    [Fact]
    public async Task A_surplus_with_no_pool_and_no_earlier_cost_needs_a_typed_cost_never_null()
    {
        var e = await CreateAsync();
        var s = await e.StockCounts.CreateSessionAsync(new DateOnly(2026, 11, 20), e.Warehouse);
        await e.StockCounts.SetCountAsync(s, e.Product, 3m);
        var ex = await Should.ThrowAsync<DomainException>(() => e.StockCounts.ApproveAsync(s));
        ex.Message.ShouldContain("تكلفة");
        (await PoolAsync(e)).Ms.ShouldBeEmpty();               // nothing posted, session still open
        await e.StockCounts.ApproveAsync(s, surplusUnitCosts: new Dictionary<Guid, decimal> { [e.Product] = 7m });
        var adj = (await PoolAsync(e)).Ms.Single();
        adj.CostAmount!.Value.Piastres.ShouldBe(2100); adj.CostUnknown.ShouldBeFalse();
    }

    [Fact]
    public async Task A_surplus_on_an_empty_pool_uses_the_last_known_cost()
    {
        var e = await CreateAsync();
        await BuyAsync(e, new DateOnly(2026, 11, 1), 5m, 8m);
        await SellAsync(e, new DateOnly(2026, 11, 2), 20m, qty: 5m);                    // pool at 0
        var s = await e.StockCounts.CreateSessionAsync(new DateOnly(2026, 11, 20), e.Warehouse);
        await e.StockCounts.SetCountAsync(s, e.Product, 2m);
        await e.StockCounts.ApproveAsync(s);
        (await PoolAsync(e)).Ms.Last().CostAmount!.Value.Piastres.ShouldBe(1600);
    }

    // ---------------- B ----------------
    [Fact]
    public async Task B_a_sale_between_counting_and_approving_is_not_a_phantom_surplus()
    {
        var e = await CreateAsync();
        await BuyAsync(e, new DateOnly(2026, 11, 1), 10m, 5m);
        var s = await e.StockCounts.CreateSessionAsync(new DateOnly(2026, 11, 27), e.Warehouse);
        await e.StockCounts.SetCountAsync(s, e.Product, 10m);                           // counted 10, book 10
        await SellAsync(e, new DateOnly(2026, 11, 27), 9m, qty: 3m);                    // sale after the count
        await e.StockCounts.ApproveAsync(s);
        var (pos, ms) = await PoolAsync(e);
        ms.ShouldNotContain(m => m.MovementType == StockMovementType.StockAdjustment);  // was: +3 phantom surplus
        pos.QuantityOnHand.Thousandths.ShouldBe(7000);
        e.Ctx.ChangeTracker.Clear();
        (await new StockCountRepository(e.Ctx).GetWithLinesAsync(s))!.Lines.Single().BookQuantity!.Value.Thousandths.ShouldBe(10000);
    }

    [Fact]
    public async Task B_a_shortage_larger_than_what_is_left_is_refused_not_driven_negative()
    {
        var e = await CreateAsync();
        await BuyAsync(e, new DateOnly(2026, 11, 1), 10m, 5m);
        var s = await e.StockCounts.CreateSessionAsync(new DateOnly(2026, 11, 27), e.Warehouse);
        await e.StockCounts.SetCountAsync(s, e.Product, 2m);                            // short by 8
        await SellAsync(e, new DateOnly(2026, 11, 27), 9m, qty: 5m);
        await Should.ThrowAsync<DomainException>(() => e.StockCounts.ApproveAsync(s));
        (await PoolAsync(e)).Pos.QuantityOnHand.Thousandths.ShouldBe(5000);
    }

    [Fact]
    public async Task B_an_empty_session_cannot_be_approved()
    {
        var e = await CreateAsync();
        var s = await e.StockCounts.CreateSessionAsync(new DateOnly(2026, 11, 27), e.Warehouse);
        await Should.ThrowAsync<DomainException>(() => e.StockCounts.ApproveAsync(s));
        e.Ctx.ChangeTracker.Clear();
        (await new StockCountRepository(e.Ctx).GetWithLinesAsync(s))!.Status.ShouldBe(StockCountStatus.Draft);
    }

    [Fact]
    public async Task B_the_count_movement_is_dated_by_the_posting_instant_with_the_session_business_date()
    {
        var e = await CreateAsync();
        await BuyAsync(e, new DateOnly(2026, 11, 27), 10m, 5m);                          // same day, earlier today
        var s = await e.StockCounts.CreateSessionAsync(new DateOnly(2026, 11, 27), e.Warehouse);
        await e.StockCounts.SetCountAsync(s, e.Product, 8m);
        await e.StockCounts.ApproveAsync(s);
        var adj = (await PoolAsync(e)).Ms.Single(m => m.MovementType == StockMovementType.StockAdjustment);
        adj.Date.ShouldBe(e.Clock.UtcNow);                                               // was: midnight of the session day
        adj.BusinessDate.ShouldBe(new DateOnly(2026, 11, 27));
    }

    // ---------------- C ----------------
    [Fact]
    public async Task C_voiding_a_purchase_whose_goods_were_sold_is_refused_and_leaves_the_pool_untouched()
    {
        var e = await CreateAsync();
        var first = await BuyAsync(e, new DateOnly(2026, 11, 1), 10m, 10m);
        await BuyAsync(e, new DateOnly(2026, 11, 2), 10m, 20m);
        await SellAsync(e, new DateOnly(2026, 11, 3), 40m, qty: 10m);                    // COGS 150.00 at the 15.00 average
        var before = await PoolAsync(e);
        var ex = await Should.ThrowAsync<DomainException>(() => e.Purchase.VoidAsync(first, "غلط"));   // was: allowed, pool qty 10 value 150 -> qty 0 value 50
        ex.Message.ShouldContain("اتصرف");
        var after = await PoolAsync(e);
        (after.Pos.QuantityOnHand, after.Pos.RawValue, after.Ms.Count).ShouldBe((before.Pos.QuantityOnHand, before.Pos.RawValue, before.Ms.Count));
        before.Pos.RawValue.ShouldBe(15000);
    }

    [Fact]
    public async Task C_voiding_an_untouched_purchase_still_works_and_zeroes_the_pool()
    {
        var e = await CreateAsync();
        var a = await BuyAsync(e, new DateOnly(2026, 11, 1), 10m, 10m);
        await e.Purchase.VoidAsync(a, "غلط");
        var (pos, _) = await PoolAsync(e);
        (pos.QuantityOnHand.Thousandths, pos.RawValue).ShouldBe((0L, 0L));
    }

    // ---------------- D ----------------
    [Fact]
    public async Task D_header_discount_and_other_charges_reach_the_stock_cost_and_void_is_exact()
    {
        var e = await CreateAsync();
        var id = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(new DateOnly(2026, 11, 1), e.Supplier, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 10m, 60m)], OtherCharges: 50m, InvoiceDiscountKind: DiscountKind.Amount, InvoiceDiscountValue: 100m));
        await e.Purchase.PostAsync(id);
        e.Ctx.ChangeTracker.Clear();
        var inv = (await new PurchaseInvoiceRepository(e.Ctx).GetWithLinesAsync(id))!;
        inv.GrandTotal.Piastres.ShouldBe(55000);                                  // 600 - 100 + 50
        var (pos, _) = await PoolAsync(e);
        pos.StockValue.Piastres.ShouldBe(55000);                                  // was 60000: discount and shipping reached no cost
        await e.Purchase.VoidAsync(id, "غلط");
        var (after, _) = await PoolAsync(e);
        (after.QuantityOnHand.Thousandths, after.RawValue).ShouldBe((0L, 0L));
    }

    [Fact]
    public async Task D_the_line_net_is_stamped_not_a_rounded_unit_price_times_quantity()
    {
        var e = await CreateAsync();
        var carton = await e.Catalog.CreateUnitAsync("كرتونة");
        var prod = await e.Catalog.CreateProductAsync(name: "صنف كرتونة", code: null, barcode: null, oem: null, aliases: [],
            units: [new CatalogService.ProductUnitInput(e.Unit, 1m), new CatalogService.ProductUnitInput(carton, 12m)], minStock: null, salePrice: null);
        var units = (await new CatalogRepository(e.Ctx).GetProductWithUnitsAsync(prod))!.Units;
        var cartonUnit = units.Single(u => u.UnitId == carton).Id;
        var id = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(new DateOnly(2026, 11, 1), e.Supplier, null, e.Warehouse, null, null,
            [new InvoiceLineInput(prod, cartonUnit, 100m, 100m)]));                // 100 cartons x 12 for 10,000.00
        await e.Purchase.PostAsync(id);
        e.Ctx.ChangeTracker.Clear();
        var ms = (await new StockRepository(e.Ctx).GetMovementsAsync(prod, e.Warehouse)).ToList();
        StockLedger.Replay(ms).QuantityOnHand.Thousandths.ShouldBe(1200000);
        StockLedger.Replay(ms).StockValue.Piastres.ShouldBe(1000000);              // was 999600 (8.33 x 1200)
    }

    [Fact]
    public async Task D_two_lines_with_a_header_discount_stamp_costs_that_sum_exactly_to_the_grand_total()
    {
        var e = await CreateAsync();
        var p2 = await e.Catalog.CreateProductAsync("P2", "صنف 2", e.Unit);
        var pu2 = (await new CatalogRepository(e.Ctx).GetProductWithUnitsAsync(p2))!.Units.First().Id;
        var id = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(new DateOnly(2026, 11, 1), e.Supplier, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 3m, 33.33m), new InvoiceLineInput(p2, pu2, 7m, 12.5m)],
            OtherCharges: 7.77m, InvoiceDiscountKind: DiscountKind.Amount, InvoiceDiscountValue: 0.33m));
        await e.Purchase.PostAsync(id);
        e.Ctx.ChangeTracker.Clear();
        var inv = (await new PurchaseInvoiceRepository(e.Ctx).GetWithLinesAsync(id))!;
        var stamped = (await new StockRepository(e.Ctx).ListAllMovementsAsync()).Where(m => m.SourceDocId == id).Sum(m => m.CostAmount!.Value.Piastres);
        stamped.ShouldBe(inv.GrandTotal.Piastres);
    }
}
