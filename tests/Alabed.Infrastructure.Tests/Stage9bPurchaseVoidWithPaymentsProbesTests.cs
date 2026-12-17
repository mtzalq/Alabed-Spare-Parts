using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>
/// Purchase-invoice void with payments: the voucher keeps everything that is not this invoice's allocation, and a
/// void that a guard refuses leaves every allocation, PaidAmount and the voucher exactly as they were.
/// </summary>
public class Stage9bPurchaseVoidWithPaymentsProbesTests
{
    private sealed class Env : IAsyncDisposable
    {
        public Microsoft.Data.Sqlite.SqliteConnection Conn = new("Data Source=:memory:");
        public AlabedDbContext Ctx = null!;
        public PurchaseInvoiceService Purchase = null!;
        public PaymentService Payments = null!;
        public SalesInvoiceService Sales = null!;
        public CatalogService Catalog = null!;
        public Guid Product, Unit, Warehouse, Supplier, Method;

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
            e.Catalog = new CatalogService(cat, uow);
            e.Purchase = new PurchaseInvoiceService(pur, cat, stock, seq, set, uow, clock, null, pays);
            e.Sales = new SalesInvoiceService(sales, pur, cat, stock, seq, pays, set, uow, clock);
            e.Payments = new PaymentService(pays, sales, pur, seq, uow, clock);
            await new SettingsService(new SettingsRepository(e.Ctx)).SetTrackInventoryAsync(true);
            e.Unit = await e.Catalog.CreateUnitAsync("قطعة");
            e.Warehouse = await e.Catalog.CreateWarehouseAsync("الرئيسي");
            e.Supplier = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
            e.Method = await e.Catalog.CreatePaymentMethodAsync("نقدي");
            e.Product = await e.Catalog.CreateProductAsync("P1", "بلية", e.Unit);
            var wu = (await cat.GetProductWithUnitsAsync(e.Product))!.Units.First().Id;
            e.Unit = wu;
            return e;
        }

        public async Task<Guid> PurchaseAsync(decimal qty = 1m, decimal price = 1000m)
        {
            var id = await Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
                new DateOnly(2026, 11, 27), Supplier, null, Warehouse, null, null,
                [new InvoiceLineInput(Product, Unit, qty, price)]));
            await Purchase.PostAsync(id);
            return id;
        }

        public ValueTask DisposeAsync() => Conn.DisposeAsync();
    }

    [Fact]
    public async Task Voiding_a_paid_purchase_invoice_removes_its_own_allocation_and_voids_the_voucher_that_was_only_for_it()
    {
        await using var e = await Env.CreateAsync();
        var inv = await e.PurchaseAsync();
        await e.Payments.CreateAsync(new DateOnly(2026, 11, 27), e.Supplier, PaymentDirection.Disbursement, 1000m, e.Method,
            [new AllocationInput(DocumentKind.PurchaseInvoice, inv, 1000m)]);
        e.Ctx.ChangeTracker.Clear();
        (await e.Ctx.PurchaseInvoices.SingleAsync()).PaidAmount.Piastres.ShouldBe(100000);

        await e.Purchase.VoidInvoiceWithPaymentsAsync(inv, "فاتورة بالخطأ");
        e.Ctx.ChangeTracker.Clear();

        var invoice = await e.Ctx.PurchaseInvoices.SingleAsync();
        invoice.Status.ShouldBe(DocumentStatus.Voided);
        invoice.PaidAmount.Piastres.ShouldBe(0);
        var voucher = await e.Ctx.PartyPayments.Include(p => p.Allocations).SingleAsync();
        voucher.Status.ShouldBe(DocumentStatus.Voided);
        voucher.Allocations.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_voucher_that_also_paid_another_invoice_keeps_that_allocation_and_stays_posted()
    {
        await using var e = await Env.CreateAsync();
        var a = await e.PurchaseAsync();
        var b = await e.PurchaseAsync();
        await e.Payments.CreateAsync(new DateOnly(2026, 11, 27), e.Supplier, PaymentDirection.Disbursement, 1500m, e.Method,
            [new AllocationInput(DocumentKind.PurchaseInvoice, a, 1000m), new AllocationInput(DocumentKind.PurchaseInvoice, b, 500m)]);
        e.Ctx.ChangeTracker.Clear();

        await e.Purchase.VoidInvoiceWithPaymentsAsync(a, "فاتورة A بالخطأ");
        e.Ctx.ChangeTracker.Clear();

        var voucher = await e.Ctx.PartyPayments.Include(p => p.Allocations).SingleAsync();
        voucher.Status.ShouldBe(DocumentStatus.Posted);
        voucher.Allocations.Count.ShouldBe(1);
        voucher.Allocations.Single().InvoiceId.ShouldBe(b);
        voucher.Allocations.Single().Amount.Piastres.ShouldBe(50000);
        (await e.Ctx.PurchaseInvoices.SingleAsync(x => x.Id == a)).PaidAmount.Piastres.ShouldBe(0);
        (await e.Ctx.PurchaseInvoices.SingleAsync(x => x.Id == b)).PaidAmount.Piastres.ShouldBe(50000);
    }

    [Fact]
    public async Task A_void_refused_by_a_guard_leaves_the_allocation_paid_amount_and_voucher_untouched()
    {
        await using var e = await Env.CreateAsync();
        var inv = await e.PurchaseAsync();
        await e.Payments.CreateAsync(new DateOnly(2026, 11, 27), e.Supplier, PaymentDirection.Disbursement, 1000m, e.Method,
            [new AllocationInput(DocumentKind.PurchaseInvoice, inv, 1000m)]);
        // Sell the whole receipt: voiding the purchase now would take stock below zero, so the stock guard refuses.
        var customer = await e.Catalog.CreatePartyAsync("C1", "عميل", PartyType.Customer);
        var sale = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            new DateOnly(2026, 11, 27), customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.Unit, 1m, 1500m)]));
        await e.Sales.PostAsync(sale, new PostSalesOptions());
        e.Ctx.ChangeTracker.Clear();

        await Should.ThrowAsync<DomainException>(() => e.Purchase.VoidInvoiceWithPaymentsAsync(inv, "محاولة"));
        e.Ctx.ChangeTracker.Clear();

        var invoice = await e.Ctx.PurchaseInvoices.SingleAsync();
        invoice.Status.ShouldBe(DocumentStatus.Posted);
        invoice.PaidAmount.Piastres.ShouldBe(100000);          // every allocation still there
        var voucher = await e.Ctx.PartyPayments.Include(p => p.Allocations).SingleAsync();
        voucher.Status.ShouldBe(DocumentStatus.Posted);
        voucher.Allocations.Count.ShouldBe(1);
        voucher.Allocations.Single().Amount.Piastres.ShouldBe(100000);
    }
}
