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
/// 10.3: a product that tracks expiry cannot be sold without a batch, the screen gets a FEFO pick to default to,
/// and a product that does not track expiry is untouched.
/// </summary>
public class Stage10SaleBatchProbesTests
{
    private sealed class Env : IAsyncDisposable
    {
        public Microsoft.Data.Sqlite.SqliteConnection Conn = new("Data Source=:memory:");
        public AlabedDbContext Ctx = null!;
        public SalesInvoiceService Sales = null!;
        public PurchaseInvoiceService Purchase = null!;
        public CatalogService Catalog = null!;
        public Guid Tracked, Plain, TrackedUnit, PlainUnit, Warehouse, Customer;

        public static async Task<Env> CreateAsync()
        {
            var e = new Env();
            await e.Conn.OpenAsync();
            e.Ctx = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(e.Conn).Options);
            await e.Ctx.Database.EnsureCreatedAsync();
            var uow = new UnitOfWork(e.Ctx);
            var cat = new CatalogRepository(e.Ctx);
            var stock = new StockRepository(e.Ctx);
            var seq = new DocumentSequenceRepository(e.Ctx);
            var set = new SettingsRepository(e.Ctx);
            var clock = new FixedClock(DateTime.UtcNow);
            var pur = new PurchaseInvoiceRepository(e.Ctx);
            var pays = new PartyPaymentRepository(e.Ctx);
            e.Catalog = new CatalogService(cat, uow);
            e.Purchase = new PurchaseInvoiceService(pur, cat, stock, seq, set, uow, clock);
            e.Sales = new SalesInvoiceService(new SalesInvoiceRepository(e.Ctx), pur, cat, stock, seq, pays, set, uow, clock);
            await new SettingsService(set).SetTrackInventoryAsync(true);
            var unit = await e.Catalog.CreateUnitAsync("قطعة");
            e.Warehouse = await e.Catalog.CreateWarehouseAsync("الرئيسي");
            e.Customer = await e.Catalog.CreatePartyAsync("C1", "عميل", PartyType.Customer);
            e.Tracked = await e.Catalog.CreateProductAsync("P1", "لبن", unit, tracksExpiry: true);
            e.Plain = await e.Catalog.CreateProductAsync("P2", "بلية", unit);
            e.TrackedUnit = (await cat.GetProductWithUnitsAsync(e.Tracked))!.Units.First().Id;
            e.PlainUnit = (await cat.GetProductWithUnitsAsync(e.Plain))!.Units.First().Id;
            return e;
        }

        public async Task ReceiptAsync(Guid product, Guid unit, decimal qty, string? batchNo, DateOnly? expiry, decimal price = 100m)
        {
            var id = await Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
                new DateOnly(2026, 11, 27), await SupplierAsync(), null, Warehouse, null, null,
                [new InvoiceLineInput(product, unit, qty, price, BatchNo: string.IsNullOrWhiteSpace(batchNo) ? null : batchNo, ExpiryDate: expiry)]));
            await Purchase.PostAsync(id);
        }

        public async Task<Guid> SupplierAsync() =>
            (await Ctx.Parties.FirstOrDefaultAsync(p => p.Type == PartyType.Supplier))?.Id
            ?? await Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);

        public ValueTask DisposeAsync() => Conn.DisposeAsync();
    }

    [Fact]
    public async Task Selling_a_tracked_product_without_a_batch_is_refused_and_nothing_is_posted()
    {
        await using var e = await Env.CreateAsync();
        await e.ReceiptAsync(e.Tracked, e.TrackedUnit, 5m, "B-1", new DateOnly(2027, 1, 1));
        e.Ctx.ChangeTracker.Clear();
        var invoice = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            new DateOnly(2026, 11, 27), e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Tracked, e.TrackedUnit, 1m, 150m)]));

        var ex = await Should.ThrowAsync<DomainException>(() => e.Sales.PostAsync(invoice, new PostSalesOptions()));
        ex.Message.ShouldBe("«لبن» بيتتبّع بالتشغيلة والصلاحية، فلازم تختار التشغيلة اللي هتتباع منها. اضغط على خانة التشغيلة وهتلاقي الأقدم صلاحية اللي فيها رصيد مختارة لك.");
        e.Ctx.ChangeTracker.Clear();
        (await e.Ctx.SalesInvoices.SingleAsync()).Status.ShouldBe(DocumentStatus.Draft);
        (await e.Ctx.StockMovements.CountAsync(m => m.MovementType == StockMovementType.SaleIssue)).ShouldBe(0);
    }

    [Fact]
    public async Task Selling_a_tracked_product_from_the_fefo_batch_succeeds_and_the_issue_carries_the_batch()
    {
        await using var e = await Env.CreateAsync();
        await e.ReceiptAsync(e.Tracked, e.TrackedUnit, 5m, "B-LATE", new DateOnly(2027, 12, 1));
        await e.ReceiptAsync(e.Tracked, e.TrackedUnit, 4m, "B-SOON", new DateOnly(2027, 2, 1));
        e.Ctx.ChangeTracker.Clear();

        var pick = await e.Sales.SuggestBatchAsync(e.Tracked, e.Warehouse);
        pick.ShouldNotBeNull();
        pick!.BatchNo.ShouldBe("B-SOON");
        pick.Available.ToUnits().ShouldBe(4m);

        var invoice = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            new DateOnly(2026, 11, 27), e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Tracked, e.TrackedUnit, 1m, 150m, BatchId: pick.BatchId)]));
        await e.Sales.PostAsync(invoice, new PostSalesOptions());

        e.Ctx.ChangeTracker.Clear();
        var issue = await e.Ctx.StockMovements.SingleAsync(m => m.MovementType == StockMovementType.SaleIssue);
        issue.BatchId.ShouldBe(pick.BatchId);
    }

    [Fact]
    public async Task The_fefo_pick_skips_a_batch_with_no_stock_left()
    {
        await using var e = await Env.CreateAsync();
        await e.ReceiptAsync(e.Tracked, e.TrackedUnit, 2m, "B-EMPTY", new DateOnly(2027, 1, 1));
        await e.ReceiptAsync(e.Tracked, e.TrackedUnit, 3m, "B-NEXT", new DateOnly(2027, 6, 1));
        e.Ctx.ChangeTracker.Clear();
        var empty = await e.Ctx.StockBatches.SingleAsync(b => b.BatchNo == "B-EMPTY");
        // Sell the whole of the earliest batch, then the pick must move to the next one.
        var first = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            new DateOnly(2026, 11, 27), e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Tracked, e.TrackedUnit, 2m, 150m, BatchId: empty.Id)]));
        await e.Sales.PostAsync(first, new PostSalesOptions());
        e.Ctx.ChangeTracker.Clear();

        var pick = await e.Sales.SuggestBatchAsync(e.Tracked, e.Warehouse);
        pick.ShouldNotBeNull();
        pick!.BatchNo.ShouldBe("B-NEXT");
    }

    [Fact]
    public async Task A_product_that_does_not_track_expiry_still_sells_without_a_batch()
    {
        await using var e = await Env.CreateAsync();
        await e.ReceiptAsync(e.Plain, e.PlainUnit, 5m, null, null);
        e.Ctx.ChangeTracker.Clear();
        var invoice = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            new DateOnly(2026, 11, 27), e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Plain, e.PlainUnit, 1m, 150m)]));
        await e.Sales.PostAsync(invoice, new PostSalesOptions());
        e.Ctx.ChangeTracker.Clear();
        var issue = await e.Ctx.StockMovements.SingleAsync(m => m.MovementType == StockMovementType.SaleIssue);
        issue.BatchId.ShouldBeNull();
    }
}
