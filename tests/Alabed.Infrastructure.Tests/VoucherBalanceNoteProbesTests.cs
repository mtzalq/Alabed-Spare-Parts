using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Services;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>
/// The balance printed on a voucher must be the ledger's own number for that voucher's moment, not the party's
/// balance today. This proves the two are the same figure: the statement's running balance on the voucher's row,
/// the note the print reads, and the party balance all agree to the piastre.
/// </summary>
public class VoucherBalanceNoteProbesTests
{
    private sealed record Env(
        AlabedDbContext Ctx, SalesInvoiceService Sales, PurchaseInvoiceService Purchase, PaymentService Payments,
        PartyLedgerService Ledger, Guid Warehouse, Guid Customer, Guid Supplier, Guid Product, Guid ProductUnit, Guid Cash, FixedClock Clock);

    private static async Task<Env> CreateAsync()
    {
        var conn = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        var c = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(conn).Options);
        await c.Database.EnsureCreatedAsync();
        var clock = new FixedClock(new DateTime(2026, 12, 10, 10, 0, 0, DateTimeKind.Utc));
        ICatalogRepository cat = new CatalogRepository(c);
        ISettingsRepository set = new SettingsRepository(c);
        IUnitOfWork uow = new UnitOfWork(c);
        var seq = new DocumentSequenceRepository(c);
        var sales = new SalesInvoiceRepository(c);
        var pur = new PurchaseInvoiceRepository(c);
        var pays = new PartyPaymentRepository(c);
        var srets = new SalesReturnRepository(c);
        var prets = new PurchaseReturnRepository(c);
        var stock = new StockRepository(c);
        var catalog = new CatalogService(cat, uow);
        var settings = new SettingsService(set, uow);
        await settings.SetTrackInventoryAsync(true);
        var salesSvc = new SalesInvoiceService(sales, pur, cat, stock, seq, pays, set, uow, clock);
        var paySvc = new PaymentService(pays, sales, pur, seq, uow, clock);
        var purSvc = new PurchaseInvoiceService(pur, cat, stock, seq, set, uow, clock);
        // Same wiring the app uses: returns included, so the balance is the full ledger.
        var ledger = new PartyLedgerService(cat, sales, pur, pays, srets, prets);

        var wh = await catalog.CreateWarehouseAsync("الرئيسي");
        var unit = await catalog.CreateUnitAsync("قطعة");
        var cash = await catalog.CreatePaymentMethodAsync("نقدي");
        var customer = await catalog.CreatePartyAsync("C1", "عميل", PartyType.Customer);
        var supplier = await catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        var prod = await catalog.CreateProductAsync("P1", "بلية", unit);
        var pu = (await cat.GetProductWithUnitsAsync(prod))!.Units.First().Id;

        // Stock so the sale can post: 20 units at 50.00.
        var pid = await purSvc.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            new DateOnly(2026, 12, 1), supplier, null, wh, null, null,
            [new InvoiceLineInput(prod, pu, 20m, 50m)]));
        await purSvc.PostAsync(pid);

        return new Env(c, salesSvc, purSvc, paySvc, ledger, wh, customer, supplier, prod, pu, cash, clock);
    }

    [Fact]
    public async Task the_balance_after_a_voucher_is_the_ledgers_running_balance_for_that_voucher()
    {
        var e = await CreateAsync();
        var day = new DateOnly(2026, 12, 2);

        // Trading on the party's account: a posted sale of 1,000.00.
        var inv = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            day, e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 10m, 100m)]));
        await e.Sales.PostAsync(inv, new PostSalesOptions());

        // Two receipts on the same day, the second later: each voucher prints its own moment.
        var v1 = await e.Payments.CreateAsync(day, e.Customer, PaymentDirection.Receipt, 300m, e.Cash, [],
            time: new TimeOnly(10, 0));
        e.Clock.UtcNow = e.Clock.UtcNow.AddMinutes(5);   // the ledger orders by (date, created instant)
        var v2 = await e.Payments.CreateAsync(day, e.Customer, PaymentDirection.Receipt, 200m, e.Cash, [],
            time: new TimeOnly(11, 0));

        var note1 = await e.Ledger.GetDocumentBalanceNoteAsync(e.Customer, v1);
        note1.PreviousBalance.Piastres.ShouldBe(100000);   // 1,000.00 owed before the first receipt
        note1.BalanceAfter.Piastres.ShouldBe(70000);       // 700.00 after it

        var note2 = await e.Ledger.GetDocumentBalanceNoteAsync(e.Customer, v2);
        note2.PreviousBalance.Piastres.ShouldBe(70000);
        note2.BalanceAfter.Piastres.ShouldBe(50000);       // 500.00 after the second

        // The same figure three ways: the note, the statement's row, and the party's balance today.
        var statement = await e.Ledger.GetStatementAsync(e.Customer);
        statement.FinalBalance.Piastres.ShouldBe(50000);
        statement.Entries.Single(x => x.DocumentId == v2).RunningBalance.Piastres.ShouldBe(50000);
        (await e.Ledger.GetBalanceAsync(e.Customer)).Piastres.ShouldBe(50000);
    }

    [Fact]
    public async Task a_voucher_printed_after_a_later_receipt_still_shows_its_own_moment()
    {
        var e = await CreateAsync();
        var day = new DateOnly(2026, 12, 2);
        var inv = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            day, e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 10m, 100m)]));
        await e.Sales.PostAsync(inv, new PostSalesOptions());

        var first = await e.Payments.CreateAsync(day, e.Customer, PaymentDirection.Receipt, 300m, e.Cash, [],
            time: new TimeOnly(9, 0));
        e.Clock.UtcNow = e.Clock.UtcNow.AddHours(6);      // the afternoon receipt is a later ledger row
        await e.Payments.CreateAsync(day, e.Customer, PaymentDirection.Receipt, 200m, e.Cash, [],
            time: new TimeOnly(15, 0));

        // Reprinting the morning voucher after the afternoon one must not show 500.00.
        (await e.Ledger.GetDocumentBalanceNoteAsync(e.Customer, first)).BalanceAfter.Piastres.ShouldBe(70000);
        (await e.Ledger.GetBalanceAsync(e.Customer)).Piastres.ShouldBe(50000);   // today, a different number
    }
}
