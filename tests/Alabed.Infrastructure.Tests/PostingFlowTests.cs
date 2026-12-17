using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

public class FixedClock(DateTime now) : ISystemClock
{
    public DateTime UtcNow { get; set; } = now;
    public DateOnly Today => DateOnly.FromDateTime(UtcNow);
}

public class PostingFlowTests
{
    private static (AlabedDbContext Ctx, Microsoft.Data.Sqlite.SqliteConnection Conn) CreateContext()
    {
        var conn = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        conn.Open();
        var options = new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(conn).Options;
        var ctx = new AlabedDbContext(options);
        ctx.Database.EnsureCreated();
        return (ctx, conn);
    }

    private sealed record Fixture(
        CatalogService Catalog, SalesInvoiceService Sales, PurchaseInvoiceService Purchase,
        PaymentService Payments, PartyLedgerService Ledger, InventoryService Inventory,
        SettingsService Settings, FixedClock Clock);

    private static Fixture Build(AlabedDbContext ctx, FixedClock clock)
    {
        ICatalogRepository catalog = new CatalogRepository(ctx);
        ISalesInvoiceRepository sales = new SalesInvoiceRepository(ctx);
        IPurchaseInvoiceRepository purchase = new PurchaseInvoiceRepository(ctx);
        IStockRepository stock = new StockRepository(ctx);
        IDocumentSequenceRepository seq = new DocumentSequenceRepository(ctx);
        IPartyPaymentRepository payments = new PartyPaymentRepository(ctx);
        ISettingsRepository settings = new SettingsRepository(ctx);
        IUnitOfWork uow = new UnitOfWork(ctx);

        var settingsService = new SettingsService(settings, uow);
        return new Fixture(
            new CatalogService(catalog, uow),
            new SalesInvoiceService(sales, purchase, catalog, stock, seq, payments, settings, uow, clock),
            new PurchaseInvoiceService(purchase, catalog, stock, seq, settings, uow, clock),
            new PaymentService(payments, sales, purchase, seq, uow, clock),
            new PartyLedgerService(catalog, sales, purchase, payments),
            new InventoryService(stock, settings),
            settingsService,
            clock);
    }

    [Fact]
    public async Task Full_slice_post_purchase_then_sale_stock_ledger_and_void()
    {
        var (ctx, conn) = CreateContext();
        await using var _ = conn;
        var f = Build(ctx, new FixedClock(new DateTime(2026, 11, 27, 10, 0, 0, DateTimeKind.Utc)));

        // Master data
        var unitId = await f.Catalog.CreateUnitAsync("قطعة");
        var warehouseId = await f.Catalog.CreateWarehouseAsync("المخزن الرئيسي");
        var cashMethodId = await f.Catalog.CreatePaymentMethodAsync("نقدي");
        var customerId = await f.Catalog.CreatePartyAsync("C-001", "عميل أحمد", PartyType.Customer, creditLimit: 5000m);
        var supplierId = await f.Catalog.CreatePartyAsync("S-001", "مورد قطع الغيار", PartyType.Supplier);
        var productId = await f.Catalog.CreateProductAsync("P-001", "بلية سكوتر", unitId);
        await f.Catalog.AddPartyOpeningBalanceAsync(customerId, 1000m, BalanceSide.Debit, new DateOnly(2026, 11, 1));

        await f.Settings.SetTrackInventoryAsync(true);

        var product = await new CatalogRepository(ctx).GetProductWithUnitsAsync(productId);
        var productUnitId = product!.Units.First().Id;

        // Purchase 10 @ 5, then 10 @ 7 (T-INV-05a shape)
        var p1 = await f.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            new DateOnly(2026, 11, 20), supplierId, "SUP-100", warehouseId, null, null,
            [new InvoiceLineInput(productId, productUnitId, 10m, 5m)]));
        var p2 = await f.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            new DateOnly(2026, 11, 21), supplierId, "SUP-101", warehouseId, null, null,
            [new InvoiceLineInput(productId, productUnitId, 10m, 7m)]));
        (await f.Purchase.PostAsync(p1)).Number.ShouldBe("1");
        (await f.Purchase.PostAsync(p2)).Number.ShouldBe("2");

        var position = await f.Inventory.GetPositionAsync(productId, warehouseId);
        position.QuantityOnHand.Thousandths.ShouldBe(20_000);
        position.AverageCost!.Value.Piastres.ShouldBe(600); // weighted average 6

        // Sale of 5 @ 10 on credit -> stock down, COGS 6, ledger up
        var saleId = await f.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            new DateOnly(2026, 11, 25), customerId, null, warehouseId, null, null,
            [new InvoiceLineInput(productId, productUnitId, 5m, 10m)]));
        var postResult = await f.Sales.PostAsync(saleId, new PostSalesOptions());
        postResult.Number.ShouldBe("1"); // own sequence per doc kind
        postResult.Warnings.ShouldBeEmpty();

        // GEN-08b: a sale that pushes the balance over the credit limit warns but still posts.
        var customer = await new CatalogRepository(ctx).GetPartyAsync(customerId);
        customer!.UpdateDetails(customer.Name, customer.Type, null, null, Money.FromPounds(1020m), null);
        await ctx.SaveChangesAsync();
        var overLimitSale = await f.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            new DateOnly(2026, 11, 25), customerId, null, warehouseId, null, null,
            [new InvoiceLineInput(productId, productUnitId, 1m, 30m)]));
        var overLimitResult = await f.Sales.PostAsync(overLimitSale, new PostSalesOptions());
        overLimitResult.Warnings.ShouldContain(PostingWarning.CreditLimitExceeded);
        customer.UpdateDetails(customer.Name, customer.Type, null, null, Money.FromPounds(5000m), null);
        await ctx.SaveChangesAsync();

        position = await f.Inventory.GetPositionAsync(productId, warehouseId);
        position.QuantityOnHand.Thousandths.ShouldBe(14_000); // 20 - 5 - 1 (over-limit sale also posts)
        position.StockValue.Piastres.ShouldBe(8_400); // 14 x 6.00

        // Negative stock is blocked (T-INV-03a)
        var bigSale = await f.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            new DateOnly(2026, 11, 26), customerId, null, warehouseId, null, null,
            [new InvoiceLineInput(productId, productUnitId, 99m, 10m)]));
        await Should.ThrowAsync<DomainException>(() =>
            f.Sales.PostAsync(bigSale, new PostSalesOptions()));

        // Partial payment then full (T-PAY-03a), ledger reflects everything (T-LED-01a shape)
        await f.Payments.CreateAsync(new DateOnly(2026, 11, 26), customerId,
            PaymentDirection.Receipt, 20m, cashMethodId,
            [new AllocationInput(DocumentKind.SalesInvoice, saleId, 20m)]);

        var sale = await new SalesInvoiceRepository(ctx).GetWithLinesAsync(saleId);
        sale!.PaymentStatus.ShouldBe(PaymentStatus.PartiallyPaid);

        await f.Payments.CreateAsync(new DateOnly(2026, 11, 27), customerId,
            PaymentDirection.Receipt, 30m, cashMethodId,
            [new AllocationInput(DocumentKind.SalesInvoice, saleId, 30m)]);

        sale = await new SalesInvoiceRepository(ctx).GetWithLinesAsync(saleId);
        sale!.PaymentStatus.ShouldBe(PaymentStatus.Paid);

        // Ledger: opening 1000 + sale 50 + over-limit sale 30 - 20 - 30 = 1030 debit.
        // (Payments: 20 against the first sale + 30 over-limit... adjusted below.)
        var statement = await f.Ledger.GetStatementAsync(customerId);
        statement.FinalBalance.Piastres.ShouldBe(103_000);
        statement.Entries.Count.ShouldBe(5); // opening + 2 sales + 2 payments

        // PO-21/P-04: a paid invoice cannot be voided directly; void its payments first.
        await Should.ThrowAsync<DomainException>(() => f.Sales.VoidAsync(saleId, "مدفوعة"));
        var paymentRepo = new PartyPaymentRepository(ctx);
        foreach (var pmt in await paymentRepo.ListPostedAsync(customerId))
            await f.Payments.VoidAsync(pmt.Id, "إلغاء لاختبار void الفاتورة");

        await f.Sales.VoidAsync(saleId, "اختبار الإلغاء");

        position = await f.Inventory.GetPositionAsync(productId, warehouseId);
        position.QuantityOnHand.Thousandths.ShouldBe(19_000); // voided sale restores 5; over-limit sale's 1 stays out

        statement = await f.Ledger.GetStatementAsync(customerId);
        // opening 1000 + over-limit sale 30 (still posted) = 1030; voided sale and payments gone.
        statement.FinalBalance.Piastres.ShouldBe(103_000);
        var voided = await new SalesInvoiceRepository(ctx).GetWithLinesAsync(saleId);
        voided!.Status.ShouldBe(DocumentStatus.Voided);
        voided.VoidReason.ShouldBe("اختبار الإلغاء");
        voided.Number.ShouldBe("1"); // number stays consumed (T-SAL-02a)
    }

    [Fact]
    public async Task Po25_price_suggestion_chain()
    {
        var (ctx, conn) = CreateContext();
        await using var _ = conn;
        var f = Build(ctx, new FixedClock(new DateTime(2026, 11, 27, 10, 0, 0, DateTimeKind.Utc)));

        var unitId = await f.Catalog.CreateUnitAsync("قطعة");
        var warehouseId = await f.Catalog.CreateWarehouseAsync("مخزن");
        var customerA = await f.Catalog.CreatePartyAsync("C-001", "عميل أ", PartyType.Customer);
        var customerB = await f.Catalog.CreatePartyAsync("C-002", "عميل ب", PartyType.Customer);
        var supplierId = await f.Catalog.CreatePartyAsync("S-001", "مورد", PartyType.Supplier);
        var productId = await f.Catalog.CreateProductAsync("P-001", "رفرف أمامي", unitId);
        var productUnitId = (await new CatalogRepository(ctx).GetProductWithUnitsAsync(productId))!.Units.First().Id;

        // No history: null
        (await f.Sales.SuggestPriceAsync(productUnitId, customerA)).ShouldBeNull();

        // Purchase posted -> last purchase cost as reference
        var p = await f.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            new DateOnly(2026, 11, 20), supplierId, null, warehouseId, null, null,
            [new InvoiceLineInput(productId, productUnitId, 10m, 5m)]));
        await f.Purchase.PostAsync(p);
        (await f.Sales.SuggestPriceAsync(productUnitId, customerA))!
            .ShouldBe(new PriceSuggestion(Money.FromPounds(5m), "LastPurchaseCost"));

        // Sale to customer B @ 8 -> any-customer last price for A
        var s1 = await f.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            new DateOnly(2026, 11, 21), customerB, null, warehouseId, null, null,
            [new InvoiceLineInput(productId, productUnitId, 1m, 8m)]));
        await f.Sales.PostAsync(s1, new PostSalesOptions());
        (await f.Sales.SuggestPriceAsync(productUnitId, customerA))!
            .ShouldBe(new PriceSuggestion(Money.FromPounds(8m), "AnyCustomerLastPrice"));

        // Sale to customer A @ 9 -> customer's own last price wins
        var s2 = await f.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            new DateOnly(2026, 11, 22), customerA, null, warehouseId, null, null,
            [new InvoiceLineInput(productId, productUnitId, 1m, 9m)]));
        await f.Sales.PostAsync(s2, new PostSalesOptions());
        (await f.Sales.SuggestPriceAsync(productUnitId, customerA))!
            .ShouldBe(new PriceSuggestion(Money.FromPounds(9m), "CustomerLastPrice"));
    }

    [Fact]
    public async Task Po20_sqlite_trigger_blocks_editing_posted_invoice_columns()
    {
        var (ctx, conn) = CreateContext();
        await using var _ = conn;
        await PostedDocumentGuards.ApplySqliteAsync(ctx);
        var triggerCount = await ctx.Database
            .SqlQuery<int>($"SELECT COUNT(*) AS \"Value\" FROM sqlite_master WHERE type = 'trigger'")
            .SingleAsync();
        triggerCount.ShouldBe(4); // one per guarded table: both invoices + both returns
        var f = Build(ctx, new FixedClock(new DateTime(2026, 11, 27, 10, 0, 0, DateTimeKind.Utc)));

        var unitId = await f.Catalog.CreateUnitAsync("قطعة");
        var warehouseId = await f.Catalog.CreateWarehouseAsync("مخزن");
        var customerId = await f.Catalog.CreatePartyAsync("C-001", "عميل", PartyType.Customer);
        var productId = await f.Catalog.CreateProductAsync("P-001", "طقم مسمار", unitId);
        await TestStock.SeedAsync(ctx, productId);
        var productUnitId = (await new CatalogRepository(ctx).GetProductWithUnitsAsync(productId))!.Units.First().Id;

        var saleId = await f.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            new DateOnly(2026, 11, 25), customerId, null, warehouseId, null, null,
            [new InvoiceLineInput(productId, productUnitId, 1m, 10m)]));
        await f.Sales.PostAsync(saleId, new PostSalesOptions());

        // Direct SQL edit of a frozen column on a posted invoice must fail.
        await Should.ThrowAsync<Microsoft.Data.Sqlite.SqliteException>(() =>
            // No WHERE: EF Core 10 stores Guid Ids as TEXT; a literal string in raw SQL can miss
            // the stored representation, and the guard must be exercised on a real row change.
            ctx.Database.ExecuteSqlRawAsync("UPDATE SalesInvoices SET Total = 1"));

        // The allowed columns (payment engine) still update.
        await ctx.Database.ExecuteSqlRawAsync("UPDATE SalesInvoices SET PaidAmount = 1000, PaymentStatus = 3");
        ctx.ChangeTracker.Clear(); // bypass the tracked-entity cache; read what the DB really holds
        (await new SalesInvoiceRepository(ctx).GetWithLinesAsync(saleId))!
            .PaymentStatus.ShouldBe(PaymentStatus.Paid);
    }
}
