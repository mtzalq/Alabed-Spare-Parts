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
/// The purchase-invoice void shares StockGuard with the transfer. Same shape as the 10.1 defect: two batches of
/// one item on one document must each be measured against their own balance, and the product across the lines.
/// </summary>
public class Stage10PurchaseVoidBatchProbesTests
{
    private sealed class Env : IAsyncDisposable
    {
        public Microsoft.Data.Sqlite.SqliteConnection Conn = new("Data Source=:memory:");
        public AlabedDbContext Ctx = null!;
        public PurchaseInvoiceService Purchase = null!;
        public CatalogService Catalog = null!;
        public Guid Product, Unit, Warehouse, Supplier;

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
            e.Catalog = new CatalogService(cat, uow);
            e.Purchase = new PurchaseInvoiceService(new PurchaseInvoiceRepository(e.Ctx), cat, stock, seq, set, uow, clock);
            await new SettingsService(set).SetTrackInventoryAsync(true);
            var unit = await e.Catalog.CreateUnitAsync("قطعة");
            e.Warehouse = await e.Catalog.CreateWarehouseAsync("الرئيسي");
            e.Supplier = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
            e.Product = await e.Catalog.CreateProductAsync("P1", "لبن", unit, tracksExpiry: true);
            e.Unit = (await cat.GetProductWithUnitsAsync(e.Product))!.Units.First().Id;
            return e;
        }

        public async Task<Guid> PurchaseTwoBatchesAsync(decimal firstQty = 2m, decimal secondQty = 8m)
        {
            var id = await Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
                new DateOnly(2026, 11, 27), Supplier, null, Warehouse, null, null,
                [new InvoiceLineInput(Product, Unit, firstQty, 100m, BatchNo: "B-OLD", ExpiryDate: new DateOnly(2027, 1, 1)),
                 new InvoiceLineInput(Product, Unit, secondQty, 100m, BatchNo: "B-NEW", ExpiryDate: new DateOnly(2027, 6, 1))]));
            await Purchase.PostAsync(id);
            return id;
        }

        public ValueTask DisposeAsync() => Conn.DisposeAsync();
    }

    [Fact]
    public async Task Voiding_a_purchase_with_two_batches_of_the_same_item_is_accepted()
    {
        await using var e = await Env.CreateAsync();
        var inv = await e.PurchaseTwoBatchesAsync();
        e.Ctx.ChangeTracker.Clear();
        var batches = await e.Ctx.StockBatches.OrderBy(b => b.BatchNo).ToListAsync();
        batches.Count.ShouldBe(2);

        await e.Purchase.VoidAsync(inv, "فاتورة بالخطأ");

        e.Ctx.ChangeTracker.Clear();
        var movements = await e.Ctx.StockMovements.Where(m => m.ProductId == e.Product).ToListAsync();
        movements.Sum(m => m.BaseQuantity.Thousandths).ShouldBe(0);
        foreach (var batch in batches)
            movements.Where(m => m.BatchId == batch.Id).Sum(m => m.BaseQuantity.Thousandths).ShouldBe(0);
    }

    [Fact]
    public async Task Voiding_is_refused_when_one_batch_of_the_invoice_would_go_below_zero()
    {
        await using var e = await Env.CreateAsync();
        var inv = await e.PurchaseTwoBatchesAsync();
        e.Ctx.ChangeTracker.Clear();
        var oldBatch = await e.Ctx.StockBatches.SingleAsync(b => b.BatchNo == "B-OLD");
        // One unit of B-OLD leaves the warehouse after the receipt: voiding the invoice would take that batch
        // below zero, so the void must be refused before anything is written.
        await new StockRepository(e.Ctx).AddMovementAsync(new StockMovement(
            e.Product, e.Warehouse, oldBatch.Id, Quantity.FromThousandths(-1000), null,
            StockMovementType.SaleIssue, DocumentKind.SalesInvoice, Guid.NewGuid(),
            DateTime.UtcNow.AddMinutes(1), DateTime.UtcNow.AddMinutes(1)));
        await e.Ctx.SaveChangesAsync();
        e.Ctx.ChangeTracker.Clear();

        await Should.ThrowAsync<DomainException>(() => e.Purchase.VoidAsync(inv, "محاولة"));
        e.Ctx.ChangeTracker.Clear();
        (await e.Ctx.PurchaseInvoices.SingleAsync()).Status.ShouldBe(DocumentStatus.Posted);
        (await e.Ctx.StockMovements.CountAsync(m => m.IsCancellation == true)).ShouldBe(0);
    }
}
