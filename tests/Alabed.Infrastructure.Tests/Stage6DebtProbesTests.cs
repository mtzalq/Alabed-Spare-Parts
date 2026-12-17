using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Returns;
using Alabed.Domain.Entities.Stock;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>
/// Stage 6 of the inspection report: one number for debt (D3, T5, T6, D9, T12).
/// Every probe is written against the figure the owner sees - what the customer still owes in the
/// aging report and in the statement - and must agree with the statement to the piastre.
/// </summary>
public class Stage6DebtProbesTests
{
    private sealed record Env(
        AlabedDbContext Ctx, CatalogService Catalog, SalesInvoiceService Sales,
        PurchaseInvoiceService Purchase, SalesReturnService SalesReturns, PaymentService Payments,
        ReportsService Reports, PartyLedgerService Ledger, InvoiceBalances Balances,
        ChequeService Cheques, InstallmentService Installments,
        Guid Warehouse, Guid Unit, Guid Customer, Guid Supplier, Guid Product, Guid ProductUnit,
        Guid Cash, FixedClock Clock);

    private static async Task<Env> CreateAsync()
    {
        var conn = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        var c = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(conn).Options);
        await c.Database.EnsureCreatedAsync();
        var clock = new FixedClock(new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc));
        ICatalogRepository cat = new CatalogRepository(c);
        ISettingsRepository set = new SettingsRepository(c);
        IUnitOfWork uow = new UnitOfWork(c);
        var seq = new DocumentSequenceRepository(c);
        var sales = new SalesInvoiceRepository(c);
        var pur = new PurchaseInvoiceRepository(c);
        var pays = new PartyPaymentRepository(c);
        var stock = new StockRepository(c);
        var catalog = new CatalogService(cat, uow);
        var settings = new SettingsService(set, uow);
        await settings.SetTrackInventoryAsync(true);
        var salesSvc = new SalesInvoiceService(sales, pur, cat, stock, seq, pays, set, uow, clock);
        var purSvc = new PurchaseInvoiceService(pur, cat, stock, seq, set, uow, clock);
        var sretRepo = new SalesReturnRepository(c);
        var pretRepo = new PurchaseReturnRepository(c);
        var sretSvc = new SalesReturnService(sretRepo, sales, cat, stock, seq, pays, set, uow, clock);
        var chqRepo = new ChequeRepository(c);
        var paySvc = new PaymentService(pays, sales, pur, seq, uow, clock, cheques: chqRepo);
        // Same wiring the app gets from DI: the statement and the aging both see the returns.
        var ledger = new PartyLedgerService(cat, sales, pur, pays, sretRepo, pretRepo);
        var reports = new ReportsService(cat, sales, pur, pays,
            new ExpenseRepository(c), new ChequeRepository(c), stock, ledger,
            installmentRepo: new InstallmentRepository(c),
            salesReturns: sretRepo, purchaseReturns: pretRepo);

        var wh = await catalog.CreateWarehouseAsync("الرئيسي");
        var unit = await catalog.CreateUnitAsync("قطعة");
        var customer = await catalog.CreatePartyAsync("C1", "عميل", PartyType.Customer);
        var supplier = await catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        var prod = await catalog.CreateProductAsync("P1", "بلية", unit);
        var pu = (await cat.GetProductWithUnitsAsync(prod))!.Units.First().Id;
        var cash = await catalog.CreatePaymentMethodAsync("نقدي", isCash: true);

        var balances = new InvoiceBalances(sales, pur, pays, sretRepo, pretRepo);
        var chequeSvc = new ChequeService(chqRepo, cat, paySvc, uow, clock);
        var installmentSvc = new InstallmentService(new InstallmentRepository(c), sales, uow);
        return new Env(c, catalog, salesSvc, purSvc, sretSvc, paySvc, reports, ledger, balances,
            chequeSvc, installmentSvc,
            wh, unit, customer, supplier, prod, pu, cash, clock);
    }

    private static async Task BuyAsync(Env e, decimal qty, decimal cost)
    {
        var id = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            e.Clock.Today, e.Supplier, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, qty, cost)]));
        await e.Purchase.PostAsync(id);
    }

    private static async Task<Guid> SellAsync(Env e, decimal qty, decimal price)
    {
        var id = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            e.Clock.Today, e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, qty, price)]));
        await e.Sales.PostAsync(id, new PostSalesOptions());
        return id;
    }

    // ---------------- T5/D3: a receipt written without allocations leaves the debtor a debtor ----------------
    [Fact]
    public async Task T5_a_receipt_that_was_never_allocated_leaves_the_customer_looking_like_a_debtor()
    {
        var e = await CreateAsync();
        await BuyAsync(e, 100m, 10m);
        var first = await SellAsync(e, 10m, 10m);    // 100.00
        var second = await SellAsync(e, 20m, 10m);   // 200.00

        // The vouchers screen writes the receipt and passes no allocations (this is the D3 gap).
        await e.Payments.CreateAsync(e.Clock.Today, e.Customer,
            PaymentDirection.Receipt, 150m, e.Cash, [], null, default);

        var asOf = e.Clock.Today;
        var aging = await e.Reports.GetDebtAgingAsync(asOf);
        var statement = await e.Ledger.GetBalanceAsync(e.Customer);

        // The statement is the truth: 300.00 billed, 150.00 paid, 150.00 still owed.
        statement.Piastres.ShouldBe(15000);

        // The aging must say the same thing, and it must be the oldest invoice that got the money.
        var mine = aging.Rows.Where(r => r.PartyId == e.Customer).ToList();
        mine.Sum(r => r.Outstanding.Piastres).ShouldBe(statement.Piastres);
        // Oldest first: the first invoice is paid off and drops out of the report, the money that is
        // left sits on the second one.
        mine.ShouldNotContain(r => r.InvoiceId == first);
        mine.Single(r => r.InvoiceId == second).Outstanding.Piastres.ShouldBe(15000);
    }

    // ---------------- T6: a paid invoice with a partial return, then the installments ----------------
    [Fact]
    public async Task T6_the_installment_basis_after_a_partial_return_on_a_paid_invoice()
    {
        var e = await CreateAsync();
        await BuyAsync(e, 100m, 10m);
        var invoiceId = await SellAsync(e, 10m, 10m);   // 100.00

        await e.Installments.SetScheduleAsync(invoiceId,
            [new InstallmentInput(e.Clock.Today.AddDays(30), 50m),
             new InstallmentInput(e.Clock.Today.AddDays(60), 50m)], default);

        await e.Payments.CreateAsync(e.Clock.Today, e.Customer, PaymentDirection.Receipt, 40m, e.Cash, [], null, default);
        (await e.Balances.RemainingAsync(DocumentKind.SalesInvoice, invoiceId)).Piastres.ShouldBe(6000);

        e.Ctx.ChangeTracker.Clear();
        var invoice = (await new SalesInvoiceRepository(e.Ctx).GetWithLinesAsync(invoiceId))!;
        var line = invoice.Lines.Single();
        var retId = await e.SalesReturns.CreateDraftAsync(new CreateSalesReturnInput(
            e.Clock.Today, e.Customer, e.Warehouse, invoiceId, null,
            [new SalesReturnLineInput(line.Id, line.ProductId, line.ProductUnitId, 2m, null)]));   // 20.00 back
        await e.SalesReturns.PostAsync(retId, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع"));

        // 100.00 - 40.00 paid - 20.00 returned = 40.00 still owed, and the schedule must say the same.
        (await e.Balances.RemainingAsync(DocumentKind.SalesInvoice, invoiceId)).Piastres.ShouldBe(4000);
        var due = await e.Reports.GetDueInstallmentsAsync(e.Clock.Today.AddDays(60));
        due.Sum(r => r.Outstanding.Piastres).ShouldBe(4000);
    }

    // ---------------- D3: a cheque collection closes a partly returned invoice ----------------
    [Fact]
    public async Task D3_a_cheque_collection_closes_a_partly_returned_invoice()
    {
        var e = await CreateAsync();
        await BuyAsync(e, 100m, 10m);
        var invoiceId = await SellAsync(e, 10m, 10m);   // 100.00

        e.Ctx.ChangeTracker.Clear();
        var invoice = (await new SalesInvoiceRepository(e.Ctx).GetWithLinesAsync(invoiceId))!;
        var line = invoice.Lines.Single();
        var retId = await e.SalesReturns.CreateDraftAsync(new CreateSalesReturnInput(
            e.Clock.Today, e.Customer, e.Warehouse, invoiceId, null,
            [new SalesReturnLineInput(line.Id, line.ProductId, line.ProductUnitId, 3m, null)]));   // 30.00 back
        await e.SalesReturns.PostAsync(retId, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع"));
        (await e.Balances.RemainingAsync(DocumentKind.SalesInvoice, invoiceId)).Piastres.ShouldBe(7000);

        // The customer hands over a cheque for exactly what is left; collecting it must close the invoice.
        var chequeId = await e.Cheques.RecordAsync(ChequeDirection.Incoming, e.Customer, "501", "بنك",
            e.Clock.Today, 70m);
        await e.Cheques.CollectAsync(chequeId, e.Cash);

        (await e.Balances.RemainingAsync(DocumentKind.SalesInvoice, invoiceId)).Piastres.ShouldBe(0);
        var aging = await e.Reports.GetDebtAgingAsync(e.Clock.Today);
        aging.Rows.ShouldNotContain(r => r.InvoiceId == invoiceId);
    }

    // ---------------- T6: voiding the return puts the schedule back to the piastre ----------------
    [Fact]
    public async Task T6_voiding_the_return_puts_the_installments_back()
    {
        var e = await CreateAsync();
        await BuyAsync(e, 100m, 10m);
        var invoiceId = await SellAsync(e, 10m, 10m);   // 100.00

        await e.Installments.SetScheduleAsync(invoiceId,
            [new InstallmentInput(e.Clock.Today.AddDays(30), 50m),
             new InstallmentInput(e.Clock.Today.AddDays(60), 50m)], default);
        var before = (await e.Reports.GetDueInstallmentsAsync(e.Clock.Today.AddDays(60)))
            .Sum(r => r.Outstanding.Piastres);
        before.ShouldBe(10000);

        e.Ctx.ChangeTracker.Clear();
        var invoice = (await new SalesInvoiceRepository(e.Ctx).GetWithLinesAsync(invoiceId))!;
        var line = invoice.Lines.Single();
        var retId = await e.SalesReturns.CreateDraftAsync(new CreateSalesReturnInput(
            e.Clock.Today, e.Customer, e.Warehouse, invoiceId, null,
            [new SalesReturnLineInput(line.Id, line.ProductId, line.ProductUnitId, 4m, null)]));
        await e.SalesReturns.PostAsync(retId, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع"));
        (await e.Reports.GetDueInstallmentsAsync(e.Clock.Today.AddDays(60)))
            .Sum(r => r.Outstanding.Piastres).ShouldBe(6000);

        await e.SalesReturns.VoidAsync(retId, "المرتجع اتسجل بالغلط");

        // Back to the original state exactly, not approximately.
        (await e.Reports.GetDueInstallmentsAsync(e.Clock.Today.AddDays(60)))
            .Sum(r => r.Outstanding.Piastres).ShouldBe(before);
        (await e.Balances.RemainingAsync(DocumentKind.SalesInvoice, invoiceId)).Piastres.ShouldBe(10000);
    }

    // ---------------- repair: a legacy PaidAmount with no allocation row ----------------
    [Fact]
    public async Task Repair_writes_the_missing_allocation_and_changes_no_money()
    {
        var e = await CreateAsync();
        await BuyAsync(e, 100m, 10m);
        var invoiceId = await SellAsync(e, 10m, 10m);   // 100.00

        // Legacy shape: money recorded on the invoice, no allocation row anywhere (how old rows look).
        e.Ctx.ChangeTracker.Clear();
        var legacy = (await new SalesInvoiceRepository(e.Ctx).GetWithLinesAsync(invoiceId))!;
        legacy.ApplyPaymentState(Money.FromPounds(40m));
        await e.Ctx.SaveChangesAsync();
        e.Ctx.ChangeTracker.Clear();

        var repair = new LegacyPaidAmountRepair(new SalesInvoiceRepository(e.Ctx), new PurchaseInvoiceRepository(e.Ctx),
            new PartyPaymentRepository(e.Ctx), new DocumentSequenceRepository(e.Ctx), new UnitOfWork(e.Ctx), e.Clock);

        var dry = await repair.RunAsync(e.Cash);
        dry.Applied.ShouldBeFalse();
        dry.InvoicesNeedingRepair.ShouldBe(1);
        dry.RefusedRows.ShouldBeEmpty();
        // A dry run writes nothing.
        (await new PartyPaymentRepository(e.Ctx).ListPostedAsync(e.Customer, ct: default)).Count.ShouldBe(0);

        var done = await repair.RunAsync(e.Cash, apply: true);
        done.Applied.ShouldBeTrue();
        done.InvoicesFixed.ShouldBe(1);
        done.VouchersWritten.ShouldBe(1);

        e.Ctx.ChangeTracker.Clear();
        (await new PartyPaymentRepository(e.Ctx).GetAllocatedTotalAsync(DocumentKind.SalesInvoice, invoiceId, default))
            .Piastres.ShouldBe(4000);
        (await new SalesInvoiceRepository(e.Ctx).GetWithLinesAsync(invoiceId))!.PaidAmount.Piastres.ShouldBe(4000);
        (await e.Balances.RemainingAsync(DocumentKind.SalesInvoice, invoiceId)).Piastres.ShouldBe(6000);

        // Running it again finds nothing: the repair is idempotent.
        var again = await repair.RunAsync(e.Cash, apply: true);
        again.InvoicesNeedingRepair.ShouldBe(0);
        again.VouchersWritten.ShouldBe(0);
    }

    // ---------------- D1/C2 (stage 9): voiding an invoice keeps the rest of the shared voucher ----------------
    [Fact]
    public async Task D1_voiding_an_invoice_leaves_the_other_invoices_on_the_same_voucher_alone()
    {
        var e = await CreateAsync();
        await BuyAsync(e, 100m, 10m);
        var a = await SellAsync(e, 10m, 10m);    // 100.00
        var b = await SellAsync(e, 20m, 10m);    // 200.00

        // One receipt of 500.00: 100.00 on A, 200.00 on B, 200.00 left as the customer's credit.
        var voucherId = await e.Payments.CreateAsync(e.Clock.Today, e.Customer, PaymentDirection.Receipt,
            500m, e.Cash, [new AllocationInput(DocumentKind.SalesInvoice, a, 100m),
                           new AllocationInput(DocumentKind.SalesInvoice, b, 200m)], null, default);

        // The screen's old road refuses outright once an invoice has payments: the owner is stuck.
        await Should.ThrowAsync<DomainException>(() => e.Sales.VoidAsync(a, "فاتورة غلط"));

        await e.Sales.VoidInvoiceWithPaymentsAsync(a, "فاتورة غلط");

        e.Ctx.ChangeTracker.Clear();
        var voucher = (await new PartyPaymentRepository(e.Ctx).GetWithAllocationsAsync(voucherId))!;
        voucher.Status.ShouldBe(DocumentStatus.Posted);                 // the voucher itself survives
        voucher.AllocatedAmount.Piastres.ShouldBe(20000);               // only B is still allocated
        voucher.Allocations.ShouldNotContain(x => x.InvoiceId == a);
        voucher.Allocations.ShouldContain(x => x.InvoiceId == b && x.Amount.Piastres == 20000);

        var invoiceA = (await new SalesInvoiceRepository(e.Ctx).GetWithLinesAsync(a))!;
        var invoiceB = (await new SalesInvoiceRepository(e.Ctx).GetWithLinesAsync(b))!;
        invoiceA.Status.ShouldBe(DocumentStatus.Voided);
        invoiceB.Status.ShouldBe(DocumentStatus.Posted);
        invoiceB.PaidAmount.Piastres.ShouldBe(20000);                    // B stays paid, no phantom debt

        (await e.Balances.RemainingAsync(DocumentKind.SalesInvoice, b)).Piastres.ShouldBe(0);
        (await e.Balances.RemainingAsync(DocumentKind.SalesInvoice, a)).Piastres.ShouldBe(0);
    }

    // ---------------- D2 (stage 9): a cheque collection voucher cannot be voided on its own ----------------
    [Fact]
    public async Task D2_a_cheque_collection_voucher_cannot_be_voided_alone()
    {
        var e = await CreateAsync();
        await BuyAsync(e, 100m, 10m);
        var invoiceId = await SellAsync(e, 10m, 10m);   // 100.00

        var chequeId = await e.Cheques.RecordAsync(ChequeDirection.Incoming, e.Customer, "777", "بنك",
            e.Clock.Today, 100m);
        await e.Cheques.CollectAsync(chequeId, e.Cash);

        e.Ctx.ChangeTracker.Clear();
        var cheque = (await new ChequeRepository(e.Ctx).GetAsync(chequeId))!;
        cheque.Status.ShouldBe(ChequeStatus.Collected);
        var voucherId = cheque.CollectionPaymentId!.Value;
        (await e.Balances.RemainingAsync(DocumentKind.SalesInvoice, invoiceId)).Piastres.ShouldBe(0);

        // Before stage 9 this succeeded: the voucher went void and the cheque stayed "collected", so the
        // same 100.00 was counted twice. Now the only road is bouncing the cheque.
        var refused = await Should.ThrowAsync<DomainException>(
            () => e.Payments.VoidAsync(voucherId, "إلغاء تجريبي"));
        refused.Message.ShouldContain("شيك");

        e.Ctx.ChangeTracker.Clear();
        (await new ChequeRepository(e.Ctx).GetAsync(chequeId))!.Status.ShouldBe(ChequeStatus.Collected);
        (await e.Balances.RemainingAsync(DocumentKind.SalesInvoice, invoiceId)).Piastres.ShouldBe(0);

        // The supported road reverses both legs: cheque and voucher.
        await e.Cheques.BounceAsync(chequeId, "الشيك رجع من البنك");
        e.Ctx.ChangeTracker.Clear();
        (await new ChequeRepository(e.Ctx).GetAsync(chequeId))!.Status.ShouldBe(ChequeStatus.Bounced);
        (await e.Balances.RemainingAsync(DocumentKind.SalesInvoice, invoiceId)).Piastres.ShouldBe(10000);
    }

    // ---------------- D3: the remaining on an invoice is one number ----------------
    [Fact]
    public async Task D3_the_remaining_on_an_invoice_takes_the_return_off_it()
    {
        var e = await CreateAsync();
        await BuyAsync(e, 100m, 10m);
        var invoiceId = await SellAsync(e, 10m, 10m);   // 100.00

        (await e.Balances.RemainingAsync(DocumentKind.SalesInvoice, invoiceId)).Piastres.ShouldBe(10000);

        e.Ctx.ChangeTracker.Clear();
        var invoice = (await new SalesInvoiceRepository(e.Ctx).GetWithLinesAsync(invoiceId))!;
        var line = invoice.Lines.Single();
        var retId = await e.SalesReturns.CreateDraftAsync(new CreateSalesReturnInput(
            e.Clock.Today, e.Customer, e.Warehouse, invoiceId, null,
            [new SalesReturnLineInput(line.Id, line.ProductId, line.ProductUnitId, 4m, null)]));
        await e.SalesReturns.PostAsync(retId, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع"));

        // 100.00 invoice, 40.00 back: the screen, the print and the aging must all say 60.00.
        (await e.Balances.RemainingAsync(DocumentKind.SalesInvoice, invoiceId)).Piastres.ShouldBe(6000);
        var aging = await e.Reports.GetDebtAgingAsync(e.Clock.Today);
        aging.Rows.Where(r => r.InvoiceId == invoiceId).Sum(r => r.Outstanding.Piastres).ShouldBe(6000);
    }

    // ---------------- T6: a return takes installments down with it ----------------
    [Fact]
    public async Task T6_a_sales_return_takes_the_due_installments_down()
    {
        var e = await CreateAsync();
        await BuyAsync(e, 100m, 10m);
        var invoiceId = await SellAsync(e, 10m, 10m);   // 100.00, unpaid

        var installments = new InstallmentService(new InstallmentRepository(e.Ctx),
            new SalesInvoiceRepository(e.Ctx), new UnitOfWork(e.Ctx));
        await installments.SetScheduleAsync(invoiceId,
            [new InstallmentInput(e.Clock.Today.AddDays(30), 50m),
             new InstallmentInput(e.Clock.Today.AddDays(60), 50m)], default);

        var before = await e.Reports.GetDueInstallmentsAsync(e.Clock.Today.AddDays(60));
        before.Sum(r => r.Outstanding.Piastres).ShouldBe(10000);   // the whole 100.00 is still owed

        e.Ctx.ChangeTracker.Clear();
        var invoice = (await new SalesInvoiceRepository(e.Ctx).GetWithLinesAsync(invoiceId))!;
        var line = invoice.Lines.Single();
        var retId = await e.SalesReturns.CreateDraftAsync(new CreateSalesReturnInput(
            e.Clock.Today, e.Customer, e.Warehouse, invoiceId, null,
            [new SalesReturnLineInput(line.Id, line.ProductId, line.ProductUnitId, 4m, null)]));
        await e.SalesReturns.PostAsync(retId, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع"));

        var after = await e.Reports.GetDueInstallmentsAsync(e.Clock.Today.AddDays(60));
        after.Sum(r => r.Outstanding.Piastres).ShouldBe(6000);     // 40.00 came back, 60.00 still owed
    }

    // ---------------- D3: one number per party - the aging adds up to the statement ----------------
    [Fact]
    public async Task D3_the_aging_rows_for_a_party_add_up_to_its_statement_balance()
    {
        var e = await CreateAsync();
        await BuyAsync(e, 100m, 10m);
        await SellAsync(e, 10m, 10m);    // 100.00 owed

        // An opening balance the customer already owed before the program, and a receipt bigger than the
        // invoice so part of it stays unallocated: both are counted by the statement, so both must appear
        // in the aging instead of being left out of the total.
        await new CatalogRepository(e.Ctx).AddOpeningBalanceAsync(new Alabed.Domain.Entities.Parties.PartyOpeningBalance(
            e.Customer, Money.FromPounds(50m), BalanceSide.Debit, e.Clock.Today.AddDays(-40)));
        await e.Payments.CreateAsync(e.Clock.Today, e.Customer, PaymentDirection.Receipt, 180m, e.Cash, [], null, default);

        var asOf = e.Clock.Today;
        var aging = await e.Reports.GetDebtAgingAsync(asOf);
        var statement = await e.Ledger.GetBalanceAsync(e.Customer);

        // 100 invoice + 50 opening - 180 paid = -30.00: the customer is in credit.
        statement.Piastres.ShouldBe(-3000);
        aging.Rows.Where(r => r.PartyId == e.Customer).Sum(r => r.Outstanding.Piastres)
            .ShouldBe(statement.Piastres);
        aging.Rows.ShouldContain(r => r.PartyId == e.Customer && r.Number == "رصيد افتتاحي");
        aging.Rows.ShouldContain(r => r.PartyId == e.Customer && r.Number == "سند غير موزّع");
    }

    // ---------------- T5: a sales return has to take the debt down with it ----------------
    [Fact]
    public async Task T5_a_sales_return_takes_the_debt_down()
    {
        var e = await CreateAsync();
        await BuyAsync(e, 100m, 10m);
        var invoiceId = await SellAsync(e, 10m, 10m);   // 100.00, unpaid

        e.Ctx.ChangeTracker.Clear();
        var invoice = (await new SalesInvoiceRepository(e.Ctx).GetWithLinesAsync(invoiceId))!;
        var line = invoice.Lines.Single();
        var retId = await e.SalesReturns.CreateDraftAsync(new CreateSalesReturnInput(
            e.Clock.Today, e.Customer, e.Warehouse, invoiceId, null,
            [new SalesReturnLineInput(line.Id, line.ProductId, line.ProductUnitId, 4m, null)]));
        await e.SalesReturns.PostAsync(retId, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع"));

        var asOf = e.Clock.Today;
        var aging = await e.Reports.GetDebtAgingAsync(asOf);
        var statement = await e.Ledger.GetBalanceAsync(e.Customer);

        // 100.00 billed - 40.00 returned = 60.00 owed, in the aging and in the statement.
        statement.Piastres.ShouldBe(6000);
        var mine = aging.Rows.Where(r => r.PartyId == e.Customer).ToList();
        mine.Sum(r => r.Outstanding.Piastres).ShouldBe(statement.Piastres);
    }
}
