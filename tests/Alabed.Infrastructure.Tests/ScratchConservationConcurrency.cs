// SUPERVISOR GATE (characterization): two concurrent outflow posts on one file-backed SQLite DB,
// each with its own context/services (mirrors SalesPostingTests.Env wiring).
using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Stock;
using Alabed.Domain.Services;
using Alabed.Infrastructure.Persistence;
using Xunit;
using Xunit.Abstractions;

namespace Alabed.Infrastructure.Tests;

public class ScratchConservationConcurrency(ITestOutputHelper output)
{
    sealed class Rig : IDisposable
    {
        public AlabedDbContext Ctx; public SalesInvoiceService Sales; public PurchaseInvoiceService Purchase; public CatalogService Catalog;
        public Rig(string file)
        {
            Ctx = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite($"Data Source={file}").Options);
            var clock = new FixedClock(new DateTime(2026, 11, 27, 10, 0, 0, DateTimeKind.Utc));
            ICatalogRepository cat = new CatalogRepository(Ctx); ISettingsRepository set = new SettingsRepository(Ctx);
            IUnitOfWork uow = new UnitOfWork(Ctx); var seq = new DocumentSequenceRepository(Ctx);
            var stock = new StockRepository(Ctx); var sales = new SalesInvoiceRepository(Ctx);
            var pur = new PurchaseInvoiceRepository(Ctx); var pay = new PartyPaymentRepository(Ctx);
            Catalog = new CatalogService(cat, uow); Sales = new SalesInvoiceService(sales, pur, cat, stock, seq, pay, set, uow, clock);
            Purchase = new PurchaseInvoiceService(pur, cat, stock, seq, set, uow, clock);
        }
        public void Dispose() => Ctx.Dispose();
    }

    [Fact]
    public async Task G6_Concurrent_outflows_on_SQLite()
    {
        var f = Path.Combine(Path.GetTempPath(), $"alabed-conc-{Guid.NewGuid():N}.db");
        try
        {
            Guid product, productUnit, warehouse;
            using (var r = new Rig(f))
            {
                r.Ctx.Database.EnsureCreated();
                var set = new SettingsService(new SettingsRepository(r.Ctx), new UnitOfWork(r.Ctx));
                await set.SetTrackInventoryAsync(true);
                var unit = await r.Catalog.CreateUnitAsync("قطعة");
                warehouse = await r.Catalog.CreateWarehouseAsync("الرئيسي");
                var sup = await r.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
                product = await r.Catalog.CreateProductAsync("P1", "بلية", unit);
                productUnit = (await new CatalogRepository(r.Ctx).GetProductWithUnitsAsync(product))!.Units.First().Id;
                var pid = await r.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
                    new DateOnly(2026, 11, 27), sup, null, warehouse, null, null,
                    [new InvoiceLineInput(product, productUnit, 10m, 100m / 7m)]));
                await r.Purchase.PostAsync(pid);
            }

            async Task<string> PostSale(decimal qty)
            {
                try
                {
                    using var r = new Rig(f);
                    var id = await r.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
                        new DateOnly(2026, 11, 28), null, null, warehouse, null, null,
                        [new InvoiceLineInput(product, productUnit, qty, 99m)]));
                    await r.Sales.PostAsync(id, new PostSalesOptions());
                    return "posted";
                }
                catch (Exception ex) { return ex.GetType().Name + ": " + ex.Message.Split('\n')[0]; }
            }

            var results = await Task.WhenAll(PostSale(4m), PostSale(4m));
            output.WriteLine($"concurrent posts: [{results[0]}] [{results[1]}]");

            using (var r = new Rig(f))
            {
                var moves = await r.Ctx.StockMovements.Where(m => m.ProductId == product)
                    .OrderBy(m => m.Date).ThenBy(m => m.CreatedAt).ToListAsync();
                foreach (var m in moves)
                    output.WriteLine($"{m.MovementType} qty {m.BaseQuantity.Thousandths}th stamp {(m.CostAmount?.Piastres.ToString() ?? "NULL")}");
                var pos = StockLedger.Replay(moves);
                output.WriteLine($"pool after: qty {pos.QuantityOnHand.Thousandths}th value {pos.StockValue.Piastres}p");
                if (pos.QuantityOnHand.Thousandths > 0)
                {
                    var id = await r.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
                        new DateOnly(2026, 11, 28), null, null, warehouse, null, null,
                        [new InvoiceLineInput(product, productUnit, pos.QuantityOnHand.Thousandths / 1000m, 99m)]));
                    await r.Sales.PostAsync(id, new PostSalesOptions());
                }
                r.Ctx.ChangeTracker.Clear();
                var end = StockLedger.Replay(await r.Ctx.StockMovements.Where(m => m.ProductId == product).ToListAsync());
                output.WriteLine($"end: qty {end.QuantityOnHand.Thousandths}th value {end.StockValue.Piastres}p");
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            foreach (var x in new[] { f, f + "-wal", f + "-shm" }) if (File.Exists(x)) File.Delete(x);
        }
    }
}
