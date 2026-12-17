using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>
/// 11.1 (T16): the expiry report on a database with real trading - a receipt in three batches, a sale that
/// consumes part of one, and a voided sale - with the rows and the numbers checked by hand.
/// </summary>
public class Stage11ExpiryReportProbesTests
{
    private sealed class Env : IAsyncDisposable
    {
        public Microsoft.Data.Sqlite.SqliteConnection Conn = new("Data Source=:memory:");
        public AlabedDbContext Ctx = null!;
        public PurchaseInvoiceService Purchase = null!;
        public SalesInvoiceService Sales = null!;
        public CatalogService Catalog = null!;
        public ReportsService Reports = null!;
        public Guid Product, Unit, Warehouse, Supplier, Customer;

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
            var sales = new SalesInvoiceRepository(e.Ctx);
            var pays = new PartyPaymentRepository(e.Ctx);
            var expenses = new ExpenseRepository(e.Ctx);
            var cheques = new ChequeRepository(e.Ctx);
            e.Catalog = new CatalogService(cat, uow);
            e.Purchase = new PurchaseInvoiceService(pur, cat, stock, seq, set, uow, clock);
            e.Sales = new SalesInvoiceService(sales, pur, cat, stock, seq, pays, set, uow, clock);
            e.Reports = new ReportsService(cat, sales, pur, pays, expenses, cheques, stock,
                new PartyLedgerService(cat, sales, pur, pays), businessDate: new BusinessDateService(clock, set));
            await new SettingsService(set).SetTrackInventoryAsync(true);
            var unit = await e.Catalog.CreateUnitAsync("قطعة");
            e.Warehouse = await e.Catalog.CreateWarehouseAsync("الرئيسي");
            e.Supplier = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
            e.Customer = await e.Catalog.CreatePartyAsync("C1", "عميل", PartyType.Customer);
            e.Product = await e.Catalog.CreateProductAsync("P1", "لبن", unit, tracksExpiry: true);
            e.Unit = (await cat.GetProductWithUnitsAsync(e.Product))!.Units.First().Id;
            return e;
        }

        public async Task ReceiptAsync(decimal qty, string batchNo, DateOnly expiry, decimal price = 100m)
        {
            var id = await Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
                new DateOnly(2026, 11, 27), Supplier, null, Warehouse, null, null,
                [new InvoiceLineInput(Product, Unit, qty, price, BatchNo: batchNo, ExpiryDate: expiry)]));
            await Purchase.PostAsync(id);
        }

        public ValueTask DisposeAsync() => Conn.DisposeAsync();
    }

    [Fact]
    public async Task The_expiry_report_lists_only_batches_inside_the_window_and_carries_the_balance_after_real_trading()
    {
        await using var e = await Env.CreateAsync();
        var asOf = new DateOnly(2026, 12, 1);
        await e.ReceiptAsync(10m, "B-EXPIRED", asOf.AddDays(-5));
        await e.ReceiptAsync(6m, "B-SOON", asOf.AddDays(10));
        await e.ReceiptAsync(8m, "B-LATE", asOf.AddDays(400));

        // Real trading on the soon-expiring batch: sell 2, and a second sale of 1 that gets voided.
        var soon = await e.Ctx.StockBatches.SingleAsync(b => b.BatchNo == "B-SOON");
        var sale1 = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            new DateOnly(2026, 11, 28), e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.Unit, 2m, 150m, BatchId: soon.Id)]));
        await e.Sales.PostAsync(sale1, new PostSalesOptions());
        var sale2 = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            new DateOnly(2026, 11, 28), e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.Unit, 1m, 150m, BatchId: soon.Id)]));
        await e.Sales.PostAsync(sale2, new PostSalesOptions());
        await e.Sales.VoidAsync(sale2, "فاتورة بالخطأ");
        e.Ctx.ChangeTracker.Clear();

        var rows = await e.Reports.GetExpiringBatchesAsync(asOf, 90);

        // B-LATE is 400 days out, so it is out of the window; the other two are in, expired first by expiry order.
        rows.Count.ShouldBe(2);
        rows[0].BatchNo.ShouldBe("B-EXPIRED");
        rows[0].OnHand.ToUnits().ShouldBe(10m);          // untouched
        rows[0].DaysLeft.ShouldBe(-5);
        rows[0].IsExpired.ShouldBeTrue();
        rows[0].ProductName.ShouldBe("لبن");
        rows[1].BatchNo.ShouldBe("B-SOON");
        rows[1].OnHand.ToUnits().ShouldBe(4m);           // 6 received - 2 sold (the voided sale is back)
        rows[1].DaysLeft.ShouldBe(10);
        rows[1].IsExpired.ShouldBeFalse();

        // A 5-day window drops B-SOON and keeps only the expired batch.
        (await e.Reports.GetExpiringBatchesAsync(asOf, 5)).Count.ShouldBe(1);
    }
}
