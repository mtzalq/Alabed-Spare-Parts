using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Returns;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>
/// D-UX-15 / DEF-141: the return-source invoice picker - posted invoices with anything left to
/// return, filters, and per-line remaining returnable quantities (RET-06 cap source).
/// </summary>
public class ReturnPickerTests
{
    public sealed class Env : IAsyncDisposable
    {
        public Microsoft.Data.Sqlite.SqliteConnection Conn = new("Data Source=:memory:");
        public AlabedDbContext Ctx = null!;
        public CatalogService Catalog = null!;
        public SalesInvoiceService Sales = null!;
        public PurchaseInvoiceService Purchase = null!;
        public SalesReturnService SalesReturns = null!;
        public PurchaseReturnService PurchaseReturns = null!;
        public Guid Product, ProductUnit, Warehouse, Customer, Customer2, Supplier, CashMethod;

        public static async Task<Env> CreateAsync()
        {
            var e = new Env(); e.Conn.Open();
            e.Ctx = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(e.Conn).Options);
            e.Ctx.Database.EnsureCreated();
            var clock = new FixedClock(new DateTime(2026, 11, 29, 10, 0, 0, DateTimeKind.Utc));
            var c = e.Ctx; ICatalogRepository cat = new CatalogRepository(c);
            ISettingsRepository set = new SettingsRepository(c); IUnitOfWork uow = new UnitOfWork(c);
            var seq = new DocumentSequenceRepository(c); var stock = new StockRepository(c);
            var sales = new SalesInvoiceRepository(c); var pur = new PurchaseInvoiceRepository(c);
            var pay = new PartyPaymentRepository(c);
            var sret = new SalesReturnRepository(c); var pret = new PurchaseReturnRepository(c);
            e.Catalog = new CatalogService(cat, uow);
            e.Sales = new SalesInvoiceService(sales, pur, cat, stock, seq, pay, set, uow, clock);
            e.Purchase = new PurchaseInvoiceService(pur, cat, stock, seq, set, uow, clock);
            e.SalesReturns = new SalesReturnService(sret, sales, cat, stock, seq, pay, set, uow, clock);
            e.PurchaseReturns = new PurchaseReturnService(pret, pur, cat, stock, seq, pay, set, uow, clock);
            var unit = await e.Catalog.CreateUnitAsync("قطعة");
            e.Warehouse = await e.Catalog.CreateWarehouseAsync("الرئيسي");
            e.Customer = await e.Catalog.CreatePartyAsync("C1", "عميل أول", PartyType.Customer);
            e.Customer2 = await e.Catalog.CreatePartyAsync("C2", "عميل ثاني", PartyType.Customer);
            e.Supplier = await e.Catalog.CreatePartyAsync("S1", "مورد رئيسي", PartyType.Supplier);
            e.Product = await e.Catalog.CreateProductAsync("P1", "بلية 30205", unit);
            await TestStock.SeedAsync(c, e.Product);
            e.CashMethod = await e.Catalog.CreatePaymentMethodAsync("نقدي");
            e.ProductUnit = (await cat.GetProductWithUnitsAsync(e.Product))!.Units.First().Id;
            return e;
        }

        public async Task<Guid> PostSale(decimal qty, decimal price, Guid? customer = null, decimal? received = null)
        {
            var id = await Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
                new DateOnly(2026, 11, 29), customer ?? Customer, null, Warehouse, null, null,
                [new InvoiceLineInput(Product, ProductUnit, qty, price)]));
            await Sales.PostAsync(id, received is null
                ? new PostSalesOptions()
                : new PostSalesOptions(FullCashPayment: true, PaymentMethodId: CashMethod, ReceivedAmount: received));
            return id;
        }

        public async Task PostSalesReturn(Guid invoiceId, Guid lineId, decimal qty)
        {
            var id = await SalesReturns.CreateDraftAsync(new CreateSalesReturnInput(
                new DateOnly(2026, 11, 29), Customer, Warehouse, invoiceId, null,
                [new SalesReturnLineInput(lineId, Product, ProductUnit, qty, null)]));
            await SalesReturns.PostAsync(id, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع"));
        }

        public async Task<Guid> PostPurchase(decimal qty, decimal price)
        {
            var id = await Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
                new DateOnly(2026, 11, 29), Supplier, null, Warehouse, null, null,
                [new InvoiceLineInput(Product, ProductUnit, qty, price)]));
            await Purchase.PostAsync(id);
            return id;
        }

        public async Task PostPurchaseReturn(Guid invoiceId, Guid lineId, decimal qty)
        {
            var id = await PurchaseReturns.CreateDraftAsync(new CreatePurchaseReturnInput(
                new DateOnly(2026, 11, 29), Supplier, Warehouse, invoiceId, null,
                [new SalesReturnLineInput(lineId, Product, ProductUnit, qty, null)]));
            await PurchaseReturns.PostAsync(id, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع"));
        }

        public ValueTask DisposeAsync() => Conn.DisposeAsync();
    }

    [Fact]
    public async Task Sales_picker_lists_posted_only_with_key_details()
    {
        await using var e = await Env.CreateAsync();
        var draft = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            new DateOnly(2026, 11, 29), e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 1m, 5m)])); // never posted: excluded
        var posted = await e.PostSale(2m, 50m, received: 100m);
        var voided = await e.PostSale(1m, 10m);
        await e.Sales.VoidAsync(voided, "غلط");

        var rows = await e.SalesReturns.ListReturnableInvoicesAsync();
        rows.Count.ShouldBe(1);
        var row = rows[0];
        row.InvoiceId.ShouldBe(posted);
        row.Number.ShouldNotBeNullOrEmpty();
        row.Date.ShouldBe(new DateOnly(2026, 11, 29));
        row.PartyName.ShouldBe("عميل أول");
        row.Total.Piastres.ShouldBe(10000);
        row.PaidAmount.Piastres.ShouldBe(10000);
        row.LineCount.ShouldBe(1);
    }

    [Fact]
    public async Task Sales_picker_filters_by_number_customer_and_take()
    {
        await using var e = await Env.CreateAsync();
        var first = await e.PostSale(1m, 10m);
        var second = await e.PostSale(1m, 20m);
        var otherCustomer = await e.PostSale(1m, 30m, customer: e.Customer2);

        var all = await e.SalesReturns.ListReturnableInvoicesAsync();
        all.Count.ShouldBe(3); // newest first
        all[0].InvoiceId.ShouldBe(otherCustomer);

        var byNumber = await e.SalesReturns.ListReturnableInvoicesAsync(numberContains: all[1].Number);
        byNumber.Count.ShouldBe(1);
        byNumber[0].InvoiceId.ShouldBe(second);

        var byCustomer = await e.SalesReturns.ListReturnableInvoicesAsync(customerId: e.Customer2);
        byCustomer.Count.ShouldBe(1);
        byCustomer[0].InvoiceId.ShouldBe(otherCustomer);

        var capped = await e.SalesReturns.ListReturnableInvoicesAsync(take: 2);
        capped.Count.ShouldBe(2);
    }

    [Fact]
    public async Task Sales_picker_excludes_fully_returned_and_lines_show_remaining()
    {
        await using var e = await Env.CreateAsync();
        var inv = await e.PostSale(5m, 20m);
        var lineId = (await new SalesInvoiceRepository(e.Ctx).GetWithLinesAsync(inv))!.Lines.Single().Id;

        await e.PostSalesReturn(inv, lineId, 2m);

        var rows = await e.SalesReturns.ListReturnableInvoicesAsync();
        rows.Count.ShouldBe(1); // partially returned: still returnable

        var lines = await e.SalesReturns.GetReturnableLinesAsync(inv);
        lines.Count.ShouldBe(1);
        lines[0].SoldQuantity.ToUnits().ShouldBe(5m);
        lines[0].AlreadyReturnedBase.ToUnits().ShouldBe(2m);
        lines[0].RemainingBase.ToUnits().ShouldBe(3m);
        lines[0].RemainingInSoldUnit.ToUnits().ShouldBe(3m);
        lines[0].UnitPrice.Piastres.ShouldBe(2000);

        await e.PostSalesReturn(inv, lineId, 3m); // returns the rest

        (await e.SalesReturns.ListReturnableInvoicesAsync()).Count.ShouldBe(0); // fully returned: excluded
        (await e.SalesReturns.GetReturnableLinesAsync(inv)).Count.ShouldBe(0);
    }

    [Fact]
    public async Task Sales_returnable_lines_refuse_a_draft()
    {
        await using var e = await Env.CreateAsync();
        var draft = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            new DateOnly(2026, 11, 29), e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 1m, 5m)]));
        var ex = await Should.ThrowAsync<DomainException>(() => e.SalesReturns.GetReturnableLinesAsync(draft));
        ex.Message.ShouldContain("فاتورة مرحلة بس");
    }

    [Fact]
    public async Task Purchase_picker_mirrors_sales()
    {
        await using var e = await Env.CreateAsync();
        var inv = await e.PostPurchase(4m, 30m);
        var lineId = (await new PurchaseInvoiceRepository(e.Ctx).GetWithLinesAsync(inv))!.Lines.Single().Id;

        await e.PostPurchaseReturn(inv, lineId, 1m);

        var rows = await e.PurchaseReturns.ListReturnableInvoicesAsync();
        rows.Count.ShouldBe(1);
        rows[0].PartyName.ShouldBe("مورد رئيسي");
        rows[0].Total.Piastres.ShouldBe(12000);

        var lines = await e.PurchaseReturns.GetReturnableLinesAsync(inv);
        lines.Count.ShouldBe(1);
        lines[0].RemainingBase.ToUnits().ShouldBe(3m);
        lines[0].UnitPrice.Piastres.ShouldBe(3000); // unit cost on the purchase side

        await e.PostPurchaseReturn(inv, lineId, 3m);
        (await e.PurchaseReturns.ListReturnableInvoicesAsync()).Count.ShouldBe(0);
    }
}
