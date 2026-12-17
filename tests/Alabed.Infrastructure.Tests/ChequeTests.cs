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

/// <summary>BNK-02/03/04: pending cheques move nothing, collection moves everything, bounce keeps the debt.</summary>
public class ChequeTests
{
    private sealed class Env : IAsyncDisposable
    {
        public required AlabedDbContext Ctx;
        public required ChequeService Cheques = null!;
        public required TreasuryJournalService Treasury = null!;
        public required PartyLedgerService Ledger = null!;
        public required Guid Cash;
        public required Guid Customer;

        public static async Task<Env> CreateAsync(decimal creditSaleTotal = 1500m)
        {
            var conn = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
            await conn.OpenAsync();
            var c = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(conn).Options);
            await c.Database.EnsureCreatedAsync();
            var clock = new FixedClock(new DateTime(2026, 11, 27, 10, 0, 0, DateTimeKind.Utc));
            ICatalogRepository cat = new CatalogRepository(c); ISettingsRepository set = new SettingsRepository(c);
            IUnitOfWork uow = new UnitOfWork(c); var seq = new DocumentSequenceRepository(c);
            var sales = new SalesInvoiceRepository(c); var pur = new PurchaseInvoiceRepository(c);
            var pays = new PartyPaymentRepository(c); var cheques = new ChequeRepository(c);
            IAuditLogRepository audit = new AuditLogRepository(c);
            var catalog = new CatalogService(cat, uow);
            var paySvc = new PaymentService(pays, sales, pur, seq, uow, clock, audit);
            var chequeSvc = new ChequeService(cheques, cat, paySvc, uow, clock, audit);
            var ledger = new PartyLedgerService(cat, sales, pur, pays);
            var treasury = new TreasuryJournalService(pays, new ExpenseRepository(c));

            var cash = await catalog.CreatePaymentMethodAsync("نقدي");
            var unit = await catalog.CreateUnitAsync("قطعة");
            var customer = await catalog.CreatePartyAsync("C1", "عميل", PartyType.Customer);
            var prod = await catalog.CreateProductAsync("P1", "بلية", unit);
            var wh = await TestStock.SeedAsync(c, prod);
            var pu = (await cat.GetProductWithUnitsAsync(prod))!.Units.First().Id;

            if (creditSaleTotal > 0)
            {
                var salesSvc = new SalesInvoiceService(sales, pur, cat, new StockRepository(c), seq, pays, set, uow, clock, audit);
                var id = await salesSvc.CreateDraftAsync(new CreateSalesInvoiceInput(
                    new DateOnly(2026, 11, 27), customer, null, wh, null, null,
                    [new InvoiceLineInput(prod, pu, 1m, creditSaleTotal)]));
                await salesSvc.PostAsync(id, new PostSalesOptions());
            }

            return new Env { Ctx = c, Cheques = chequeSvc, Treasury = treasury, Ledger = ledger, Cash = cash, Customer = customer };
        }

        public async ValueTask DisposeAsync() => await Ctx.DisposeAsync();
    }

    [Fact]
    public async Task T_BNK_02a_pending_incoming_cheque_changes_nothing()
    {
        await using var e = await Env.CreateAsync();
        var before = await e.Ledger.GetBalanceAsync(e.Customer);

        await e.Cheques.RecordAsync(ChequeDirection.Incoming, e.Customer, "123456", "بنك مصر",
            new DateOnly(2026, 12, 10), 1000m);

        // debt unchanged, treasury untouched, pending line carries the 1000
        (await e.Ledger.GetBalanceAsync(e.Customer)).ShouldBe(before);
        (await e.Treasury.GetBalanceAsync(e.Cash)).Piastres.ShouldBe(0);
        (await e.Cheques.GetPendingIncomingTotalAsync(e.Customer)).Piastres.ShouldBe(100000);
    }

    [Fact]
    public async Task T_BNK_02b_bounce_clears_pending_keeps_debt_and_reason()
    {
        await using var e = await Env.CreateAsync();
        var before = await e.Ledger.GetBalanceAsync(e.Customer);
        var id = await e.Cheques.RecordAsync(ChequeDirection.Incoming, e.Customer, "123456", "بنك مصر",
            new DateOnly(2026, 12, 10), 1000m);

        await e.Cheques.BounceAsync(id, "رصيد غير كاف");

        var cheque = (await e.Cheques.ListAsync(partyId: e.Customer)).Single();
        cheque.Status.ShouldBe(ChequeStatus.Bounced);
        cheque.BounceReason.ShouldBe("رصيد غير كاف");
        (await e.Cheques.GetPendingIncomingTotalAsync(e.Customer)).Piastres.ShouldBe(0);
        (await e.Ledger.GetBalanceAsync(e.Customer)).ShouldBe(before);
    }

    [Fact]
    public async Task T_BNK_03a_due_soon_lists_cheques_inside_the_window()
    {
        await using var e = await Env.CreateAsync();
        await e.Cheques.RecordAsync(ChequeDirection.Incoming, e.Customer, "111", "بنك مصر",
            new DateOnly(2026, 11, 29), 500m); // due in 2 days
        await e.Cheques.RecordAsync(ChequeDirection.Incoming, e.Customer, "222", "بنك مصر",
            new DateOnly(2026, 12, 20), 700m); // outside the window

        var dueSoon = await e.Cheques.GetDueSoonAsync(3);
        dueSoon.Count.ShouldBe(1);
        dueSoon[0].ChequeNumber.ShouldBe("111");
    }

    [Fact]
    public async Task T_BNK_04a_collection_moves_money_and_drops_the_debt()
    {
        await using var e = await Env.CreateAsync();
        var before = await e.Ledger.GetBalanceAsync(e.Customer);
        var id = await e.Cheques.RecordAsync(ChequeDirection.Incoming, e.Customer, "123456", "بنك مصر",
            new DateOnly(2026, 12, 10), 1000m);

        await e.Cheques.CollectAsync(id, e.Cash);

        var cheque = (await e.Cheques.ListAsync(partyId: e.Customer)).Single();
        cheque.Status.ShouldBe(ChequeStatus.Collected);
        cheque.CollectionPaymentId.ShouldNotBeNull();
        (await e.Treasury.GetBalanceAsync(e.Cash)).Piastres.ShouldBe(100000);
        (await e.Ledger.GetBalanceAsync(e.Customer)).Piastres.ShouldBe(before.Piastres - 100000);
        (await e.Cheques.GetPendingIncomingTotalAsync(e.Customer)).Piastres.ShouldBe(0);

        // the voucher is a real numbered receipt in the journal
        var journal = await e.Treasury.GetJournalAsync(e.Cash);
        journal.Single().Description.ShouldBe("سند قبض");
        journal.Single().Number.ShouldBe("1");
    }

    [Fact]
    public async Task Bounce_after_collection_voids_the_voucher_and_restores_the_debt()
    {
        await using var e = await Env.CreateAsync();
        var before = await e.Ledger.GetBalanceAsync(e.Customer);
        var id = await e.Cheques.RecordAsync(ChequeDirection.Incoming, e.Customer, "123456", "بنك مصر",
            new DateOnly(2026, 12, 10), 1000m);
        await e.Cheques.CollectAsync(id, e.Cash);

        await e.Cheques.BounceAsync(id, "توقيع مختلف");

        var cheque = (await e.Cheques.ListAsync(partyId: e.Customer)).Single();
        cheque.Status.ShouldBe(ChequeStatus.Bounced);
        (await e.Ledger.GetBalanceAsync(e.Customer)).ShouldBe(before);
        (await e.Treasury.GetBalanceAsync(e.Cash)).Piastres.ShouldBe(0);
        (await e.Ctx.PartyPayments.SingleAsync()).Status.ShouldBe(DocumentStatus.Voided);
    }
}
