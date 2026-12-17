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
/// v31: tester regression for the return picker take bug + invoice history lists,
/// F4/F5 voucher list, stocktake line delete, party edit.
/// </summary>
public class V31ExtraTests
{
    public sealed class Env : IAsyncDisposable
    {
        public Microsoft.Data.Sqlite.SqliteConnection Conn = new("Data Source=:memory:");
        public AlabedDbContext Ctx = null!;
        public CatalogService Catalog = null!;
        public SalesInvoiceService Sales = null!;
        public PurchaseInvoiceService Purchase = null!;
        public SalesReturnService SalesReturns = null!;
        public PaymentService Payments = null!;
        public StockCountService StockCounts = null!;
        public Guid Product, Product2, ProductUnit, ProductUnit2, Warehouse, Customer, CashMethod;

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
            var pay = new PartyPaymentRepository(c); var sret = new SalesReturnRepository(c);
            var sessions = new StockCountRepository(c);
            e.Catalog = new CatalogService(cat, uow);
            e.Sales = new SalesInvoiceService(sales, pur, cat, stock, seq, pay, set, uow, clock);
            e.Purchase = new PurchaseInvoiceService(pur, cat, stock, seq, set, uow, clock);
            e.SalesReturns = new SalesReturnService(sret, sales, cat, stock, seq, pay, set, uow, clock);
            e.Payments = new PaymentService(pay, sales, pur, seq, uow, clock, catalog: cat);
            e.StockCounts = new StockCountService(sessions, stock, seq, uow, clock);
            var unit = await e.Catalog.CreateUnitAsync("قطعة");
            e.Warehouse = await e.Catalog.CreateWarehouseAsync("الرئيسي");
            e.Customer = await e.Catalog.CreatePartyAsync("C1", "عميل أول", PartyType.Customer);
            e.Product = await e.Catalog.CreateProductAsync("P1", "بلية 30205", unit);
            await TestStock.SeedAsync(c, e.Product);
            e.Product2 = await e.Catalog.CreateProductAsync("P2", "بلية 30206", unit);
            await TestStock.SeedAsync(c, e.Product2);
            e.CashMethod = await e.Catalog.CreatePaymentMethodAsync("نقدي");
            e.ProductUnit = (await cat.GetProductWithUnitsAsync(e.Product))!.Units.First().Id;
            e.ProductUnit2 = (await cat.GetProductWithUnitsAsync(e.Product2))!.Units.First().Id;
            return e;
        }

        public async Task<Guid> PostSale(decimal qty, decimal price, bool fullCash = false)
        {
            var id = await Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
                new DateOnly(2026, 11, 29), Customer, null, Warehouse, null, null,
                [new InvoiceLineInput(Product, ProductUnit, qty, price)]));
            await Sales.PostAsync(id, fullCash
                ? new PostSalesOptions(FullCashPayment: true, PaymentMethodId: CashMethod, ReceivedAmount: qty * price)
                : new PostSalesOptions());
            return id;
        }

        public ValueTask DisposeAsync() => Conn.DisposeAsync();
    }

    [Fact]
    public async Task Picker_take_counts_surviving_rows_not_raw_sql_rows()
    {
        // Tester regression (v30): a newer fully-returned invoice must not eat the take budget.
        await using var e = await Env.CreateAsync();
        var older = await e.PostSale(2m, 10m);                 // number 1, returnable
        var newer = await e.PostSale(1m, 10m);                 // number 2, will be fully returned
        var newerLine = (await new SalesInvoiceRepository(e.Ctx).GetWithLinesAsync(newer))!.Lines.Single().Id;
        var ret = await e.SalesReturns.CreateDraftAsync(new CreateSalesReturnInput(
            new DateOnly(2026, 11, 29), e.Customer, e.Warehouse, newer, null,
            [new SalesReturnLineInput(newerLine, e.Product, e.ProductUnit, 1m, null)]));
        await e.SalesReturns.PostAsync(ret, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع"));

        var rows = await e.SalesReturns.ListReturnableInvoicesAsync(take: 1);
        rows.Count.ShouldBe(1);
        rows[0].InvoiceId.ShouldBe(older);
    }

    [Fact]
    public async Task Sales_history_lists_all_statuses_with_filters()
    {
        await using var e = await Env.CreateAsync();
        var draft = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            new DateOnly(2026, 11, 28), e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 1m, 5m)]));
        var posted = await e.PostSale(2m, 50m);
        var voided = await e.PostSale(1m, 10m);
        await e.Sales.VoidAsync(voided, "غلط");

        var all = await e.Sales.ListInvoiceHistoryAsync();
        all.Count.ShouldBe(3);
        all.Select(r => r.Status).ShouldContain(DocumentStatus.Draft);
        all.Select(r => r.Status).ShouldContain(DocumentStatus.Posted);
        all.Select(r => r.Status).ShouldContain(DocumentStatus.Voided);
        all.First(r => r.InvoiceId == posted).PartyName.ShouldBe("عميل أول");
        all.First(r => r.InvoiceId == posted).Total.Piastres.ShouldBe(10000);

        (await e.Sales.ListInvoiceHistoryAsync(status: DocumentStatus.Posted)).Count.ShouldBe(1);
        (await e.Sales.ListInvoiceHistoryAsync(from: new DateOnly(2026, 11, 29))).Count.ShouldBe(2);
        (await e.Sales.ListInvoiceHistoryAsync(to: new DateOnly(2026, 11, 28))).Count.ShouldBe(1);
    }

    [Fact]
    public async Task Voucher_list_shows_posted_vouchers_with_names()
    {
        await using var e = await Env.CreateAsync();
        var inv = await e.PostSale(2m, 50m);
        await e.Payments.CreateAsync(new DateOnly(2026, 11, 29), e.Customer, PaymentDirection.Receipt, 100m, e.CashMethod,
            [new AllocationInput(DocumentKind.SalesInvoice, inv, 100m)]);

        var rows = await e.Payments.ListVouchersAsync();
        rows.Count.ShouldBe(1);
        var row = rows[0];
        row.Direction.ShouldBe(PaymentDirection.Receipt);
        row.Amount.Piastres.ShouldBe(10000);
        row.PartyName.ShouldBe("عميل أول");
        row.PaymentMethodName.ShouldBe("نقدي");
        row.Number.ShouldNotBeNullOrEmpty();
        row.SourceDocumentNumber.ShouldNotBeNullOrEmpty(); // shows "من فاتورة X" target
        row.SourceDocumentNumber.ShouldBe((await new SalesInvoiceRepository(e.Ctx).GetWithLinesAsync(inv))!.Number);

        (await e.Payments.ListVouchersAsync(direction: PaymentDirection.Disbursement)).Count.ShouldBe(0);
    }

    [Fact]
    public async Task Stocktake_line_delete_only_while_draft()
    {
        await using var e = await Env.CreateAsync();
        var session = await e.StockCounts.CreateSessionAsync(new DateOnly(2026, 11, 29), e.Warehouse);
        await e.StockCounts.SetCountAsync(session, e.Product, 10m);
        await e.StockCounts.SetCountAsync(session, e.Product2, 5m);

        await e.StockCounts.RemoveCountAsync(session, e.Product2);

        var loaded = await new StockCountRepository(e.Ctx).GetWithLinesAsync(session);
        loaded!.Lines.Count.ShouldBe(1);
        loaded.Lines.Single().ProductId.ShouldBe(e.Product);

        await Should.ThrowAsync<DomainException>(() => e.StockCounts.RemoveCountAsync(session, e.Product2)); // not in session

        await e.StockCounts.ApproveAsync(session);
        var ex = await Should.ThrowAsync<DomainException>(() => e.StockCounts.RemoveCountAsync(session, e.Product));
        ex.Message.ShouldContain("معتمدة");
    }

    [Fact]
    public async Task Party_edit_updates_details_and_protects_the_cash_customer_name()
    {
        await using var e = await Env.CreateAsync();
        await e.Catalog.UpdatePartyAsync(e.Customer, "عميل أول جديد", PartyType.Customer, "01000000000", null, 500m, null);
        e.Ctx.ChangeTracker.Clear();
        var party = await new CatalogRepository(e.Ctx).GetPartyAsync(e.Customer);
        party!.Name.ShouldBe("عميل أول جديد");
        party.Phone.ShouldBe("01000000000");
        party.CreditLimit!.Value.Piastres.ShouldBe(50000);

        var cashId = await e.Catalog.GetOrCreateCashCustomerAsync();
        var ex = await Should.ThrowAsync<DomainException>(() =>
            e.Catalog.UpdatePartyAsync(cashId, "اسم آخر", PartyType.Customer, null, null, null, null));
        ex.Message.ShouldContain("لا يتغير اسمه");

        await Should.ThrowAsync<DomainException>(() =>
            e.Catalog.UpdatePartyAsync(Guid.NewGuid(), "x", PartyType.Customer, null, null, null, null));
    }
}
