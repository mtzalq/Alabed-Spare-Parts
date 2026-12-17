using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// Build 1 acceptance, application level, real SQLite. T-SAL-09a/c, T-GEN-05a, T-SAL-02a, T-INV-03a.
public class SalesPostingTests
{
    public sealed class Env : IAsyncDisposable
    {
        public Microsoft.Data.Sqlite.SqliteConnection Conn = new("Data Source=:memory:");
        public AlabedDbContext Ctx = null!;
        public CatalogService Catalog = null!; public SalesInvoiceService Sales = null!;
        public PurchaseInvoiceService Purchase = null!; public SettingsService Settings = null!;
        public Guid Product, ProductUnit, Warehouse, Customer;
        public static async Task<Env> CreateAsync(bool trackInventory = false)
        {
            var e = new Env(); e.Conn.Open();
            e.Ctx = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(e.Conn).Options);
            e.Ctx.Database.EnsureCreated();
            var clock = new FixedClock(new DateTime(2026, 11, 27, 10, 0, 0, DateTimeKind.Utc));
            var c = e.Ctx; ICatalogRepository cat = new CatalogRepository(c);
            ISettingsRepository set = new SettingsRepository(c); IUnitOfWork uow = new UnitOfWork(c);
            var seq = new DocumentSequenceRepository(c); var stock = new StockRepository(c);
            var sales = new SalesInvoiceRepository(c); var pur = new PurchaseInvoiceRepository(c);
            var pay = new PartyPaymentRepository(c);
            e.Catalog = new CatalogService(cat, uow); e.Settings = new SettingsService(set, uow);
            e.Sales = new SalesInvoiceService(sales, pur, cat, stock, seq, pay, set, uow, clock);
            e.Purchase = new PurchaseInvoiceService(pur, cat, stock, seq, set, uow, clock);
            var unit = await e.Catalog.CreateUnitAsync("قطعة");
            e.Warehouse = await e.Catalog.CreateWarehouseAsync("الرئيسي");
            e.Customer = await e.Catalog.CreatePartyAsync("C1", "نقدي", PartyType.Customer);
            e.Product = await e.Catalog.CreateProductAsync("P1", "بلية 30205", unit);
            if (!trackInventory) await TestStock.SeedAsync(c, e.Product);
            await e.Settings.SetTrackInventoryAsync(trackInventory);
            e.ProductUnit = (await cat.GetProductWithUnitsAsync(e.Product))!.Units.First().Id;
            return e;
        }
        public Task<Guid> Draft(decimal qty, decimal price) => Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            new DateOnly(2026, 11, 27), Customer, null, Warehouse, null, null,
            [new InvoiceLineInput(Product, ProductUnit, qty, price)]));
        public ValueTask DisposeAsync() => Conn.DisposeAsync();
    }

    [Fact] public async Task T_GEN_05a_price_with_3_decimals_rounds_on_entry_and_line_total()
    {
        await using var e = await Env.CreateAsync();
        var id = await e.Draft(1.125m, 33.333m);
        var inv = await new SalesInvoiceRepository(e.Ctx).GetWithLinesAsync(id);
        inv!.Lines.Single().UnitPrice.Piastres.ShouldBe(3333);
        inv.Total.Piastres.ShouldBe(3750);
    }

    [Fact] public async Task T_SAL_09a_received_1000_on_750_gives_change_250_and_survives_reload()
    {
        await using var e = await Env.CreateAsync();
        var m = await e.Catalog.CreatePaymentMethodAsync("نقدي");   // premise change (fix 1): received cash needs a method so it becomes a receipt
        var id = await e.Draft(1m, 750m);
        await e.Sales.PostAsync(id, new PostSalesOptions(ReceivedAmount: 1000m, PaymentMethodId: m));
        e.Ctx.ChangeTracker.Clear();                        // simulate reopen
        var inv = await new SalesInvoiceRepository(e.Ctx).GetWithLinesAsync(id);
        inv!.ReceivedAmount!.Value.Piastres.ShouldBe(100000);
        inv.ChangeGiven!.Value.Piastres.ShouldBe(25000);
    }

    [Fact] public async Task T_SAL_02a_numbers_are_consecutive_and_voided_number_stays_reserved()
    {
        await using var e = await Env.CreateAsync();
        var a = await e.Draft(1m, 10m); var b = await e.Draft(1m, 10m);
        (await e.Sales.PostAsync(a, new PostSalesOptions())).Number.ShouldBe("1");
        (await e.Sales.PostAsync(b, new PostSalesOptions())).Number.ShouldBe("2");
        await e.Sales.VoidAsync(a, "خطأ إدخال");
        var c = await e.Draft(1m, 10m);
        (await e.Sales.PostAsync(c, new PostSalesOptions())).Number.ShouldBe("3");
    }

    [Fact] public async Task T_INV_03a_selling_more_than_stock_is_blocked()
    {
        await using var e = await Env.CreateAsync(trackInventory: true);
        var id = await e.Draft(5m, 10m);
        await Should.ThrowAsync<DomainException>(() => e.Sales.PostAsync(id, new PostSalesOptions()));
    }

    // ---- Spec gaps found (spec says X, code does Y). Skipped so the suite stays green; see report. ----

    [Fact]
    public async Task T_SAL_09b_received_less_than_total_gives_no_negative_change()
    {
        await using var e = await Env.CreateAsync();
        var m = await e.Catalog.CreatePaymentMethodAsync("نقدي");
        var id = await e.Draft(1m, 750m);
        await e.Sales.PostAsync(id, new PostSalesOptions(ReceivedAmount: 500m, AllowCreditRemainder: true, PaymentMethodId: m));
        var inv = await new SalesInvoiceRepository(e.Ctx).GetWithLinesAsync(id);
        (inv!.ChangeGiven is null || !inv.ChangeGiven.Value.IsNegative).ShouldBeTrue();
    }

    [Fact]
    public async Task SAL_17_zero_price_line_is_rejected()
    {
        await using var e = await Env.CreateAsync();
        await Should.ThrowAsync<DomainException>(async () =>
        {
            var id = await e.Draft(1m, 0m);
            await e.Sales.PostAsync(id, new PostSalesOptions());
        });
    }
}

public class CreditRemainderTests
{
    [Fact]
    public async Task T_SAL_09b_received_below_total_is_refused_by_default()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync();
        var id = await e.Draft(1m, 750m);
        await Should.ThrowAsync<DomainException>(() =>
            e.Sales.PostAsync(id, new PostSalesOptions(ReceivedAmount: 500m)));
    }

    [Fact]
    public async Task T_SAL_09b_credit_remainder_posts_partial_when_explicitly_allowed()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync();
        var method = await e.Catalog.CreatePaymentMethodAsync("نقدي");
        var id = await e.Draft(1m, 750m);
        await e.Sales.PostAsync(id, new PostSalesOptions(
            ReceivedAmount: 500m, AllowCreditRemainder: true, PaymentMethodId: method));

        e.Ctx.ChangeTracker.Clear();
        var inv = await new SalesInvoiceRepository(e.Ctx).GetWithLinesAsync(id);
        inv!.PaidAmount.Piastres.ShouldBe(50_000);
        inv.PaymentStatus.ShouldBe(PaymentStatus.PartiallyPaid);
        inv.ChangeGiven.ShouldBeNull(); // never negative

        // The 250 remainder stays on the customer's account (credit).
        var ledger = new PartyLedgerService(
            new CatalogRepository(e.Ctx), new SalesInvoiceRepository(e.Ctx),
            new PurchaseInvoiceRepository(e.Ctx), new PartyPaymentRepository(e.Ctx));
        (await ledger.GetBalanceAsync(e.Customer)).Piastres.ShouldBe(25_000);
    }

    [Fact]
    public async Task Credit_remainder_on_the_walkin_cash_customer_is_refused_SAL_09b()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync();
        // Simulates the gateway: "no customer picked" became the walk-in cash customer id (SAL-15).
        var cashId = await e.Catalog.GetOrCreateCashCustomerAsync();
        var pm = await e.Catalog.CreatePaymentMethodAsync("نقدي");
        var id = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            new DateOnly(2026, 11, 27), cashId, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 1m, 100m)]));

        var ex = await Should.ThrowAsync<DomainException>(() =>
            e.Sales.PostAsync(id, new PostSalesOptions(ReceivedAmount: 60m, AllowCreditRemainder: true, PaymentMethodId: pm)));
        ex.Message.ShouldBe("اختار العميل الأول عشان الباقي يتسجل عليه");

        // A named customer still posts with the remainder.
        var ok = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            new DateOnly(2026, 11, 27), e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 1m, 100m)]));
        await e.Sales.PostAsync(ok, new PostSalesOptions(ReceivedAmount: 60m, AllowCreditRemainder: true, PaymentMethodId: pm));
        (await new SalesInvoiceRepository(e.Ctx).GetWithLinesAsync(ok))!.Status.ShouldBe(DocumentStatus.Posted);
    }
}
