using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Returns;
using Alabed.Domain.Entities.Stock;
using Alabed.Domain.Services;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>
/// v25 end-to-end scenario: thirty mixed shop days posted ONLY through the real services
/// (cash/credit sales, linked and unlinked returns, purchases with header discount and other
/// charges, allocated and unallocated payments, cheques incl. a collected-then-bounced one,
/// expenses, income vouchers, treasury and warehouse transfers, stock counts, and voids of an
/// invoice, an invoice-with-payments, a return, a payment, an expense and an income voucher).
/// Then every derived number must tie out against an independent recomputation from the raw
/// documents: stock = movement replay, party balances = document sums, treasury = journal sums,
/// dashboard = its report sources, income statement and balance sheet arithmetic + sources.
/// </summary>
public class ShopWeekScenarioTests
{
    [Fact]
    public async Task Thirty_mixed_days_then_every_ledger_ties_out()
    {
        var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        var c = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(conn).Options);
        await c.Database.EnsureCreatedAsync();
        var day0 = new DateTime(2026, 10, 1, 10, 0, 0, DateTimeKind.Utc);
        var clock = new FixedClock(day0);
        void Day(int n) => clock.UtcNow = day0.AddDays(n - 1);

        ICatalogRepository cat = new CatalogRepository(c);
        ISettingsRepository set = new SettingsRepository(c);
        IUnitOfWork uow = new UnitOfWork(c);
        var seq = new DocumentSequenceRepository(c);
        var sales = new SalesInvoiceRepository(c); var pur = new PurchaseInvoiceRepository(c);
        var pays = new PartyPaymentRepository(c); var stock = new StockRepository(c);
        var srets = new SalesReturnRepository(c); var prets = new PurchaseReturnRepository(c);
        var expenses = new ExpenseRepository(c); var expenseCats = new ExpenseCategoryRepository(c);
        var incomes = new IncomeVoucherRepository(c); var cheques = new ChequeRepository(c);
        var transfers = new TreasuryTransferRepository(c); var stockTransfers = new StockTransferRepository(c);
        var counts = new StockCountRepository(c);

        var catalog = new CatalogService(cat, uow);
        var settings = new SettingsService(set, uow);
        var payments = new PaymentService(pays, sales, pur, seq, uow, clock, salesReturns: srets, purchaseReturns: prets);
        var salesSvc = new SalesInvoiceService(sales, pur, cat, stock, seq, pays, set, uow, clock, salesReturns: srets);
        var purSvc = new PurchaseInvoiceService(pur, cat, stock, seq, set, uow, clock, purchaseReturns: prets);
        var sretSvc = new SalesReturnService(srets, sales, cat, stock, seq, pays, set, uow, clock);
        var pretSvc = new PurchaseReturnService(prets, pur, cat, stock, seq, pays, set, uow, clock);
        var expenseSvc = new ExpenseService(expenses, expenseCats, cat, seq, uow, clock);
        var incomeSvc = new IncomeVoucherService(incomes, expenseCats, cat, seq, uow, clock);
        var chequeSvc = new ChequeService(cheques, cat, payments, uow, clock);
        var ttransfers = new TreasuryTransferService(transfers, cat, seq, uow, clock);
        var wtransfers = new WarehouseTransferService(stockTransfers, stock, cat, set, seq, uow, clock);
        var countSvc = new StockCountService(counts, stock, seq, uow, clock);
        var ledger = new PartyLedgerService(cat, sales, pur, pays, salesReturns: srets, purchaseReturns: prets);
        var treasury = new TreasuryJournalService(pays, expenses, incomes, transfers);
        var reports = new ReportsService(cat, sales, pur, pays, expenses, cheques, stock, ledger,
            incomes, transfers, salesReturns: srets);
        var dashboard = new DashboardService(cat, sales, pays, cheques, treasury, reports, clock);

        await settings.SetTrackInventoryAsync(true);

        // ---- master data ----
        var unit = await catalog.CreateUnitAsync("قطعة");
        var wh1 = await catalog.CreateWarehouseAsync("الرئيسي");
        var wh2 = await catalog.CreateWarehouseAsync("الفرع");
        var cash = await catalog.CreatePaymentMethodAsync("نقدي");
        var bank = await catalog.CreatePaymentMethodAsync("بنك", isCash: false);
        var rentCat = await expenseSvc.AddCategoryAsync("إيجار");
        var c1 = await catalog.CreatePartyAsync("C1", "عادل", PartyType.Customer);
        var c2 = await catalog.CreatePartyAsync("C2", "سامح", PartyType.Customer);
        var s1 = await catalog.CreatePartyAsync("S1", "المورد", PartyType.Supplier);
        var s2 = await catalog.CreatePartyAsync("S2", "جملة", PartyType.Supplier);
        var cashCustomer = await catalog.GetOrCreateCashCustomerAsync();
        var pA = await catalog.CreateProductAsync("P-A", "بلية", unit);
        var pB = await catalog.CreateProductAsync("P-B", "فلتر", unit);
        var pC = await catalog.CreateProductAsync("P-C", "طرمبة", unit);
        var puA = (await cat.GetProductWithUnitsAsync(pA))!.Units.First().Id;
        var puB = (await cat.GetProductWithUnitsAsync(pB))!.Units.First().Id;
        var puC = (await cat.GetProductWithUnitsAsync(pC))!.Units.First().Id;

        async Task Open(Guid product, decimal qty, long costPiastres) =>
            await stock.AddMovementAsync(new StockMovement(
                product, wh1, null, Quantity.FromUnits(qty), Money.FromPiastres(costPiastres),
                StockMovementType.OpeningBalance, DocumentKind.OpeningBalance, product,
                clock.UtcNow, clock.UtcNow));
        await Open(pA, 100m, 150); await Open(pB, 50m, 300); await Open(pC, 20m, 1000);

        // ---- posting helpers (services only) ----
        async Task<Guid> Sell(Guid customer, Guid wh, (Guid p, Guid pu, decimal q, decimal price)[] lines,
            PostSalesOptions? options = null, DiscountKind headerKind = DiscountKind.None, decimal headerValue = 0m)
        {
            var id = await salesSvc.CreateDraftAsync(new CreateSalesInvoiceInput(
                clock.Today, customer, null, wh, null, null,
                lines.Select(l => new InvoiceLineInput(l.p, l.pu, l.q, l.price)).ToArray(),
                InvoiceDiscountKind: headerKind, InvoiceDiscountValue: headerValue));
            await salesSvc.PostAsync(id, options ?? new PostSalesOptions());
            return id;
        }
        async Task<Guid> Buy(Guid supplier, (Guid p, Guid pu, decimal q, decimal cost)[] lines,
            DiscountKind headerKind = DiscountKind.None, decimal headerValue = 0m, decimal otherCharges = 0m)
        {
            var id = await purSvc.CreateDraftAsync(new CreatePurchaseInvoiceInput(
                clock.Today, supplier, null, wh1, null, null,
                lines.Select(l => new InvoiceLineInput(l.p, l.pu, l.q, l.cost)).ToArray(),
                otherCharges, headerKind, headerValue));
            await purSvc.PostAsync(id);
            return id;
        }
        async Task<Guid> ReturnSale(Guid invoiceId, Guid sourceLineProduct, Guid pu, decimal qty,
            RefundMethod method, Guid? refundMethodId = null)
        {
            var invoice = (await sales.GetWithLinesAsync(invoiceId))!;
            var line = invoice.Lines.First(l => l.ProductId == sourceLineProduct);
            var id = await sretSvc.CreateDraftAsync(new CreateSalesReturnInput(
                clock.Today, invoice.CustomerId ?? cashCustomer, wh1, invoiceId, null,
                [new SalesReturnLineInput(line.Id, line.ProductId, line.ProductUnitId, qty, null)]));
            await sretSvc.PostAsync(id, new PostReturnOptions(method, "مرتجع", refundMethodId));
            return id;
        }

        // ---- thirty days ----
        Guid buy1 = Guid.Empty, sale3 = Guid.Empty, sale5 = Guid.Empty, sale18 = Guid.Empty, ret6 = Guid.Empty, pay25 = Guid.Empty;
        for (var day = 1; day <= 30; day++)
        {
            Day(day);
            switch (day)
            {
                case 1:
                    buy1 = await Buy(s1, [(pA, puA, 100m, 2.00m)], DiscountKind.Percentage, 5m, otherCharges: 10m);
                    await Buy(s1, [(pB, puB, 50m, 3.00m)]);
                    var buyC = await Buy(s2, [(pC, puC, 20m, 10.00m)]);
                    await payments.CreateAsync(clock.Today, s2, PaymentDirection.Disbursement, 200m, cash,
                        [new AllocationInput(DocumentKind.PurchaseInvoice, buyC, 200m)]);
                    break;
                case 2:
                    await Sell(cashCustomer, wh1, [(pA, puA, 5m, 4.00m)],
                        new PostSalesOptions(FullCashPayment: true, PaymentMethodId: cash));
                    break;
                case 3:
                    sale3 = await Sell(c1, wh1, [(pA, puA, 10m, 4.00m), (pB, puB, 5m, 8.00m)],
                        headerKind: DiscountKind.Percentage, headerValue: 10m);
                    break;
                case 4:
                    // Stage 6: an unallocated receipt is now spread over the customer's open invoices by
                    // default. This case exists to test unallocated credit and ApplyCreditAsync, so it
                    // asks for the voucher to stay unallocated.
                    await payments.CreateAsync(clock.Today, c1, PaymentDirection.Receipt, 20m, cash, [],
                        autoAllocate: false);
                    break;
                case 5:
                    sale5 = await Sell(c1, wh1, [(pB, puB, 3m, 8.00m)]);
                    await payments.ApplyCreditAsync(c1, DocumentKind.SalesInvoice, sale5);
                    break;
                case 6:
                    ret6 = await ReturnSale(sale3, pA, puA, 2m, RefundMethod.CreditBalance);
                    break;
                case 7:
                    var sale2 = (await sales.ListPostedAsync(ct: default)).First(i => i.Date == clock.Today.AddDays(-5));
                    await ReturnSale(sale2.Id, pA, puA, 1m, RefundMethod.CashRefund, cash);
                    break;
                case 8:
                    var exp8 = await expenseSvc.RecordAsync(clock.Today, rentCat, 30m, cash);
                    var inc8 = await incomeSvc.RecordAsync(clock.Today, rentCat, 15m, cash);
                    _ = (exp8, inc8);
                    break;
                case 9:
                    await ttransfers.TransferAsync(clock.Today, cash, bank, 50m);
                    break;
                case 10:
                    await wtransfers.TransferAsync(clock.Today, wh1, wh2, [new StockTransferLineInput(pA, 10m)]);
                    await Sell(cashCustomer, wh2, [(pA, puA, 4m, 4.00m)],
                        new PostSalesOptions(FullCashPayment: true, PaymentMethodId: cash));
                    break;
                case 11:
                    var ch11 = await chequeSvc.RecordAsync(ChequeDirection.Incoming, c1, "CH-1", "بنك مصر", clock.Today.AddDays(2), 30m);
                    _ = ch11;
                    break;
                case 12:
                    await payments.CreateAsync(clock.Today, s1, PaymentDirection.Disbursement, 100m, cash,
                        [new AllocationInput(DocumentKind.PurchaseInvoice, buy1, 100m)]);
                    break;
                case 13:
                    var chq1 = (await cheques.ListAsync(status: ChequeStatus.Pending)).Single(x => x.ChequeNumber == "CH-1");
                    await chequeSvc.CollectAsync(chq1.Id, bank);
                    break;
                case 14:
                    await chequeSvc.RecordAsync(ChequeDirection.Incoming, c2, "CH-2", "بنك مصر", clock.Today.AddDays(1), 40m);
                    break;
                case 15:
                    var chq2 = (await cheques.ListAsync(status: ChequeStatus.Pending)).Single(x => x.ChequeNumber == "CH-2");
                    await chequeSvc.CollectAsync(chq2.Id, bank);
                    break;
                case 16:
                    var chq2b = (await cheques.ListAsync(status: ChequeStatus.Collected)).Single(x => x.ChequeNumber == "CH-2");
                    await chequeSvc.BounceAsync(chq2b.Id, "رصيد لا يكفي");
                    break;
                case 17:
                    var session = await countSvc.CreateSessionAsync(clock.Today, wh1);
                    var bookA = StockLedger.Replay(await stock.GetMovementsAsync(pA, wh1)).QuantityOnHand.ToUnits();
                    var bookB = StockLedger.Replay(await stock.GetMovementsAsync(pB, wh1)).QuantityOnHand.ToUnits();
                    await countSvc.SetCountAsync(session, pA, bookA + 2m);   // surplus 2
                    await countSvc.SetCountAsync(session, pB, bookB);        // exact: no movement
                    await countSvc.ApproveAsync(session);
                    break;
                case 18:
                    sale18 = await Sell(c2, wh1, [(pC, puC, 2m, 15.00m)]);
                    await salesSvc.VoidAsync(sale18, "غلط في الإدخال");
                    break;
                case 19:
                    var sale19 = await Sell(c1, wh1, [(pA, puA, 3m, 4.00m)],
                        new PostSalesOptions(FullCashPayment: true, PaymentMethodId: cash));
                    await salesSvc.VoidInvoiceWithPaymentsAsync(sale19, "تراجع عن البيع");
                    break;
                case 20:
                    await expenseSvc.RecordAsync(clock.Today, rentCat, 20m, bank);
                    await incomeSvc.RecordAsync(clock.Today, rentCat, 25m, bank);
                    var expToVoid = (await expenses.ListAsync()).First(e => e.Amount.Piastres == 3000);
                    await expenseSvc.VoidAsync(expToVoid.Id, "قيد مكرر");
                    var incToVoid = (await incomes.ListAsync()).First(v => v.Amount.Piastres == 1500);
                    await incomeSvc.VoidAsync(incToVoid.Id, "قيد مكرر");
                    break;
                case 21:
                    var buyDoc = (await pur.GetWithLinesAsync(buy1))!;
                    var buyLine = buyDoc.Lines.Single(l => l.ProductId == pA);
                    var pretId = await pretSvc.CreateDraftAsync(new CreatePurchaseReturnInput(
                        clock.Today, s1, wh1, buy1, null,
                        [new SalesReturnLineInput(buyLine.Id, pA, puA, 5m, null)]));
                    await pretSvc.PostAsync(pretId, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع"));
                    break;
                case 22:
                    // Stage 6: cheque collection now spreads over the oldest invoice, so sale3 already
                    // carries part of the money. 45.00 no longer fits; the service must refuse it and the
                    // real voucher takes exactly what is left.
                    await Should.ThrowAsync<DomainException>(() => payments.CreateAsync(clock.Today, c1,
                        PaymentDirection.Receipt, 50m, cash,
                        [new AllocationInput(DocumentKind.SalesInvoice, sale3, 45m)]));
                    await payments.CreateAsync(clock.Today, c1, PaymentDirection.Receipt, 50m, cash,
                        [new AllocationInput(DocumentKind.SalesInvoice, sale3, 42m)]);
                    break;
                case 23:
                    {
                        var sale23 = await salesSvc.CreateDraftAsync(new CreateSalesInvoiceInput(
                            clock.Today, cashCustomer, null, wh1, null, null,
                            [new InvoiceLineInput(pB, puB, 2m, 8.00m, DiscountKind.Percentage, 25m)]));
                        await salesSvc.PostAsync(sale23,
                            new PostSalesOptions(FullCashPayment: true, PaymentMethodId: cash));
                        break;
                    }
                case 24:
                    await sretSvc.VoidAsync(ret6, "المرتجع اتسجل بالغلط");
                    break;
                case 25:
                    var session2 = await countSvc.CreateSessionAsync(clock.Today, wh2);
                    var bookA2 = StockLedger.Replay(await stock.GetMovementsAsync(pA, wh2)).QuantityOnHand.ToUnits();
                    await countSvc.SetCountAsync(session2, pA, bookA2 - 1m);  // shortage 1
                    await countSvc.ApproveAsync(session2);
                    pay25 = await payments.CreateAsync(clock.Today, s1, PaymentDirection.Disbursement, 50m, cash, []);
                    break;
                case 26:
                    await payments.CreateAsync(clock.Today, c1, PaymentDirection.Receipt, 10m, cash, []);
                    break;
                case 27:
                    await incomeSvc.RecordAsync(clock.Today, rentCat, 10m, bank);
                    await expenseSvc.RecordAsync(clock.Today, rentCat, 5m, cash);
                    break;
                case 28:
                    await Sell(c2, wh1, [(pB, puB, 2m, 8.00m)]);
                    break;
                case 29:
                    var pay29 = await payments.CreateAsync(clock.Today, c2, PaymentDirection.Receipt, 10m, cash, []);
                    await payments.VoidAsync(pay29, "اتدفع بالغلط");
                    _ = pay25;
                    break;
                case 30:
                    await Sell(cashCustomer, wh1, [(pA, puA, 2m, 4.00m)],
                        new PostSalesOptions(FullCashPayment: true, PaymentMethodId: cash));
                    break;
            }
        }

        // ================= invariants =================
        var allSales = await sales.ListPostedAsync(ct: default);
        var allPurchases = await pur.ListPostedAsync(ct: default);
        var allSReturns = await srets.ListPostedAsync(ct: default);
        var allPReturns = await prets.ListPostedAsync(ct: default);
        var allPayments = await pays.ListPostedAsync(null, default);
        var allExpenses = await expenses.ListAsync();
        var allIncomes = await incomes.ListAsync();
        var allTransfers = await transfers.ListAsync();

        // (1) stock = movement replay, per product per warehouse, never negative along the way.
        foreach (var (product, _) in new[] { (pA, 0), (pB, 0), (pC, 0) })
        {
            foreach (var wh in new[] { wh1, wh2 })
            {
                var moves = await stock.GetMovementsAsync(product, wh);
                var replay = StockLedger.Replay(moves).QuantityOnHand;
                var valuation = (await reports.GetStockValuationAsync(wh))
                    .SingleOrDefault(r => r.ProductId == product);
                (valuation?.OnHand ?? Quantity.Zero).ShouldBe(replay);

                var rows = await reports.GetItemMovementsAsync(product, wh);
                rows.Count.ShouldBe(moves.Count);
                foreach (var row in rows)
                    row.RunningOnHand.IsNegative.ShouldBeFalse(
                        $"{product} went negative in {wh} at {row.Date}");
                if (rows.Count > 0)
                    rows[^1].RunningOnHand.ShouldBe(replay);
            }
        }

        // (2) party balances = independent document sums.
        long ExpectedBalance(Guid partyId)
        {
            var piastres = 0L;
            piastres += allSales.Where(i => i.CustomerId == partyId).Sum(i => i.Total.Piastres);
            piastres -= allSReturns.Where(r => r.CustomerId == partyId).Sum(r => r.Total.Piastres);
            piastres -= allPurchases.Where(i => i.SupplierId == partyId).Sum(i => i.GrandTotal.Piastres);
            piastres += allPReturns.Where(r => r.SupplierId == partyId).Sum(r => r.Total.Piastres);
            piastres -= allPayments.Where(p => p.PartyId == partyId && p.Direction == PaymentDirection.Receipt).Sum(p => p.Amount.Piastres);
            piastres += allPayments.Where(p => p.PartyId == partyId && p.Direction == PaymentDirection.Disbursement).Sum(p => p.Amount.Piastres);
            return piastres;
        }
        foreach (var party in new[] { c1, c2, s1, s2, cashCustomer })
        {
            (await ledger.GetBalanceAsync(party)).Piastres.ShouldBe(ExpectedBalance(party));
            (await ledger.GetStatementAsync(party)).FinalBalance.Piastres.ShouldBe(ExpectedBalance(party));
        }

        // (3) treasury = journal sums, per method.
        long ExpectedTreasury(Guid methodId)
        {
            var piastres = 0L;
            piastres += allPayments.Where(p => p.PaymentMethodId == methodId && p.Direction == PaymentDirection.Receipt).Sum(p => p.Amount.Piastres);
            piastres -= allPayments.Where(p => p.PaymentMethodId == methodId && p.Direction == PaymentDirection.Disbursement).Sum(p => p.Amount.Piastres);
            piastres -= allExpenses.Where(e => e.PaymentMethodId == methodId).Sum(e => e.Amount.Piastres);
            piastres += allIncomes.Where(v => v.PaymentMethodId == methodId).Sum(v => v.Amount.Piastres);
            piastres += allTransfers.Where(t => t.ToMethodId == methodId).Sum(t => t.Amount.Piastres);
            piastres -= allTransfers.Where(t => t.FromMethodId == methodId).Sum(t => t.Amount.Piastres);
            return piastres;
        }
        (await treasury.GetBalanceAsync(cash)).Piastres.ShouldBe(ExpectedTreasury(cash));
        (await treasury.GetBalanceAsync(bank)).Piastres.ShouldBe(ExpectedTreasury(bank));

        // (4) dashboard = its report sources (day 30).
        var today = clock.Today;
        var tiles = await dashboard.GetAsync(topDebtors: 10);
        tiles.TodaySales.Piastres.ShouldBe(allSales.Where(i => i.Date == today).Sum(i => i.Total.Piastres));
        tiles.TodayReceipts.Piastres.ShouldBe(allPayments
            .Where(p => p.Date == today && p.Direction == PaymentDirection.Receipt).Sum(p => p.Amount.Piastres));
        tiles.CashInDrawer.Piastres.ShouldBe(ExpectedTreasury(cash));

        var aging = await reports.GetDebtAgingAsync(today);
        // Stage 6 (D3): the aging now nets opening balances and unallocated vouchers, so a party can end up
        // in credit. The debtors tile is for money owed, so a credit balance is not a debtor.
        var expectedDebtors = aging.Rows.Where(r => r.IsCustomer)
            .GroupBy(r => r.PartyId)
            .Select(g => (PartyId: g.Key, Outstanding: g.Sum(r => r.Outstanding.Piastres), Oldest: g.Max(r => r.DaysPast)))
            .Where(x => x.Outstanding > 0)
            .OrderByDescending(x => x.Outstanding).ToList();
        tiles.TopDebtors.Select(d => (d.PartyId, d.Outstanding.Piastres, d.OldestDaysPast))
            .ShouldBe(expectedDebtors.Select(d => (d.PartyId, d.Outstanding, d.Oldest)).ToList());

        var pending = await cheques.ListAsync(status: ChequeStatus.Pending);
        tiles.IncomingChequesDueThisWeek.Piastres.ShouldBe(pending
            .Where(x => x.Direction == ChequeDirection.Incoming && x.DueDate >= today && x.DueDate <= today.AddDays(7))
            .Sum(x => x.Amount.Piastres));
        tiles.IncomingChequesOverdue.Piastres.ShouldBe(pending
            .Where(x => x.Direction == ChequeDirection.Incoming && x.DueDate < today).Sum(x => x.Amount.Piastres));

        // (5) income statement ties out (whole month).
        var isx = await reports.GetIncomeStatementAsync(new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 30));
        isx.Revenue.Piastres.ShouldBe(allSales.Sum(i => i.Total.Piastres));
        isx.SalesReturns.Piastres.ShouldBe(allSReturns.Sum(r => r.Total.Piastres));
        isx.NetRevenue.Piastres.ShouldBe(isx.Revenue.Piastres - isx.SalesReturns.Piastres);
        isx.Expenses.Piastres.ShouldBe(allExpenses.Sum(e => e.Amount.Piastres));
        isx.OtherIncome.Piastres.ShouldBe(allIncomes.Sum(v => v.Amount.Piastres));
        isx.GrossProfit.Piastres.ShouldBe(isx.NetRevenue.Piastres - isx.CostOfGoodsSold.Piastres);
        // Stage 5 (DEF-5): the counted shortage on day 25 is a stock loss and now comes off the profit line.
        isx.StockLoss.Piastres.ShouldBeGreaterThan(0);
        isx.NetProfit.Piastres.ShouldBe(isx.GrossProfit.Piastres - isx.Expenses.Piastres
            + isx.OtherIncome.Piastres - isx.StockLoss.Piastres);
        isx.CostOfGoodsSold.IsNegative.ShouldBeFalse();

        // (6) balance sheet ties out at day 30.
        var bs = await reports.GetBalanceSheetAsync(today);
        bs.TotalAssets.Piastres.ShouldBe(bs.CashAndBanks.Piastres + bs.Inventory.Piastres
            + bs.CustomerReceivables.Piastres + bs.ChequesUnderCollection.Piastres);
        bs.TotalAssets.Piastres.ShouldBe(bs.TotalLiabilities.Piastres + bs.Equity.Piastres);
        bs.CashAndBanks.Piastres.ShouldBe(ExpectedTreasury(cash) + ExpectedTreasury(bank));
        var valuationTotal = (await reports.GetStockValuationAsync()).Sum(r => r.StockValue.Piastres);
        bs.Inventory.Piastres.ShouldBe(valuationTotal);
        var expectedReceivables = 0L; var expectedPayables = 0L;
        foreach (var party in new[] { c1, c2, s1, s2, cashCustomer })
        {
            var bal = ExpectedBalance(party);
            if (bal > 0 && (party == c1 || party == c2 || party == cashCustomer)) expectedReceivables += bal;
            if (bal < 0 && (party == s1 || party == s2)) expectedPayables += -bal;
        }
        bs.CustomerReceivables.Piastres.ShouldBe(expectedReceivables);
        bs.SupplierPayables.Piastres.ShouldBe(expectedPayables);
        bs.ChequesUnderCollection.Piastres.ShouldBe(pending
            .Where(x => x.Direction == ChequeDirection.Incoming).Sum(x => x.Amount.Piastres));

        // (7) document numbers are unique per kind across everything posted.
        void AssertUnique(IEnumerable<string?> numbers, string kind) =>
            numbers.Where(n => n is not null).GroupBy(n => n).Any(g => g.Count() > 1)
                .ShouldBeFalse($"{kind} numbers must be unique");
        AssertUnique(allSales.Select(i => i.Number), "sales");
        AssertUnique(allPurchases.Select(i => i.Number), "purchases");
        AssertUnique(allSReturns.Select(r => r.Number), "sales returns");
        AssertUnique(allPReturns.Select(r => r.Number), "purchase returns");
        AssertUnique(allPayments.Select(p => p.Number), "payments");

        c.Dispose(); conn.Dispose();
    }
}
