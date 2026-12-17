using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Payments;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>Build 1 acceptance gaps closed on the backend: T-PAY-01a/T-TRE-02a, T-SAL-09c, T-SAL-15a.</summary>
public class AcceptanceGapTests
{
    private sealed class Env : IAsyncDisposable
    {
        public required Microsoft.Data.Sqlite.SqliteConnection Conn;
        public required AlabedDbContext Ctx;
        public required CatalogService Catalog = null!;
        public required SalesInvoiceService Sales = null!;
        public required PaymentService Payments = null!;
        public required PartyLedgerService Ledger = null!;
        public required TreasuryJournalService Treasury = null!;
        public required Guid Cash;
        public required Guid Customer;
        public required Guid Product;
        public required Guid ProductUnit;
        public required Guid Warehouse;

        public static async Task<Env> CreateAsync()
        {
            var conn = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
            await conn.OpenAsync();
            var c = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(conn).Options);
            await c.Database.EnsureCreatedAsync();
            var clock = new FixedClock(new DateTime(2026, 11, 27, 10, 0, 0, DateTimeKind.Utc));
            ICatalogRepository cat = new CatalogRepository(c); ISettingsRepository set = new SettingsRepository(c);
            IUnitOfWork uow = new UnitOfWork(c); var seq = new DocumentSequenceRepository(c);
            var sales = new SalesInvoiceRepository(c); var pur = new PurchaseInvoiceRepository(c);
            var pays = new PartyPaymentRepository(c);
            var catalog = new CatalogService(cat, uow);
            var salesSvc = new SalesInvoiceService(sales, pur, cat, new StockRepository(c), seq, pays, set, uow, clock);
            var paySvc = new PaymentService(pays, sales, pur, seq, uow, clock);
            var ledger = new PartyLedgerService(cat, sales, pur, pays);
            var treasury = new TreasuryJournalService(pays, new ExpenseRepository(c));

            var cash = await catalog.CreatePaymentMethodAsync("نقدي");
            var unit = await catalog.CreateUnitAsync("قطعة");
            var customer = await catalog.CreatePartyAsync("C1", "عميل", PartyType.Customer);
            var prod = await catalog.CreateProductAsync("P1", "بلية", unit);
            var warehouseId = await TestStock.SeedAsync(c, prod);
            var pu = (await cat.GetProductWithUnitsAsync(prod))!.Units.First().Id;

            return new Env
            {
                Conn = conn, Ctx = c, Catalog = catalog, Sales = salesSvc, Payments = paySvc,
                Ledger = ledger, Treasury = treasury, Cash = cash, Customer = customer,
                Product = prod, ProductUnit = pu, Warehouse = warehouseId,
            };
        }

        public async ValueTask DisposeAsync() { await Ctx.DisposeAsync(); await Conn.DisposeAsync(); }
    }

    [Fact]
    public async Task T_PAY_01a_TRE_02a_receipt_shows_in_statement_and_raises_treasury()
    {
        await using var e = await Env.CreateAsync();

        // opening 1000 debit + invoice 500 -> balance 1500; receipt 700 -> 800
        var opening = new Alabed.Domain.Entities.Parties.PartyOpeningBalance(
            e.Customer, Money.FromPounds(1000m), BalanceSide.Debit, new DateOnly(2026, 11, 1));
        e.Ctx.PartyOpeningBalances.Add(opening);
        await e.Ctx.SaveChangesAsync();
        var inv = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            new DateOnly(2026, 11, 2), e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 1m, 500m)]));
        await e.Sales.PostAsync(inv, new PostSalesOptions());

        await e.Payments.CreateAsync(new DateOnly(2026, 11, 3), e.Customer,
            PaymentDirection.Receipt, 700m, e.Cash, []);

        // statement carries the voucher line, final balance 800 debit (T-LED-01a shape)
        var statement = await e.Ledger.GetStatementAsync(e.Customer);
        statement.FinalBalance.Piastres.ShouldBe(80000);
        statement.Entries.Select(x => x.Description)
            .ShouldBe(["رصيد أول المدة", "فاتورة بيع", "سند قبض"]);

        // treasury rose by exactly the receipt (T-TRE-02a)
        (await e.Treasury.GetBalanceAsync(e.Cash)).Piastres.ShouldBe(70000);
        var journal = await e.Treasury.GetJournalAsync(e.Cash);
        journal.Single().AmountIn.Piastres.ShouldBe(70000);
    }

    [Fact]
    public async Task T_SAL_09c_received_stored_change_derived_identical_after_reopen()
    {
        await using var e = await Env.CreateAsync();

        var inv = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            new DateOnly(2026, 11, 27), e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 1m, 750m)]));
        await e.Sales.PostAsync(inv, new PostSalesOptions(ReceivedAmount: 1000m, PaymentMethodId: e.Cash));
        var invoiceId = inv;

        // "reopen": a fresh context over the same database, no tracked entities
        await using var c2 = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>()
            .UseSqlite(e.Conn).Options);
        var reloaded = await new SalesInvoiceRepository(c2).GetWithLinesAsync(invoiceId);

        reloaded.ShouldNotBeNull();
        reloaded.ReceivedAmount!.Value.Piastres.ShouldBe(100000);   // stored on the header (DEF-44)
        reloaded.ChangeGiven.ShouldNotBeNull();                     // derived, never stored
        reloaded.ChangeGiven.Value.Piastres.ShouldBe(25000);
        reloaded.ChangeGiven.Value.ShouldBe(reloaded.ReceivedAmount!.Value - reloaded.Total);
    }

    [Fact]
    public async Task T_SAL_15a_quick_sale_lands_on_the_default_cash_customer_statement()
    {
        await using var e = await Env.CreateAsync();

        var cashCustomer = await e.Catalog.GetOrCreateCashCustomerAsync();
        var inv = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            new DateOnly(2026, 11, 27), cashCustomer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 1m, 250m)]));
        await e.Sales.PostAsync(inv, new PostSalesOptions());

        var statement = await e.Ledger.GetStatementAsync(cashCustomer);
        statement.FinalBalance.Piastres.ShouldBe(25000);
        statement.Entries.Single().Description.ShouldBe("فاتورة بيع");

        // the same default customer is reused, never duplicated
        (await e.Catalog.GetOrCreateCashCustomerAsync()).ShouldBe(cashCustomer);
    }
}
