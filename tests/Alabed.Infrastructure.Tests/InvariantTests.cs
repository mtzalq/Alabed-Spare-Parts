using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Payments;
using Alabed.Domain.Entities.Returns;
using Alabed.Domain.Services;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>
/// Invariant suite: seeded random sequences of every document type, then independent
/// recomputation from the raw tables. Party balance = sum of posted documents; treasury =
/// receipts - disbursements - expenses; stock = movement sums; value never negative; no
/// number gaps (voids keep their numbers); voided documents contribute nothing.
/// </summary>
public class InvariantTests
{
    private sealed class Rig : IAsyncDisposable
    {
        public required AlabedDbContext Ctx;
        public required CatalogService Catalog = null!;
        public required SalesInvoiceService Sales = null!;
        public required PurchaseInvoiceService Purchases = null!;
        public required PaymentService Payments = null!;
        public required SalesReturnService SalesReturns = null!;
        public required ExpenseService Expenses = null!;
        public required ChequeService Cheques = null!;
        public required PartyLedgerService Ledger = null!;
        public required TreasuryJournalService Treasury = null!;
        public required Guid Warehouse;
        public required Guid Cash;
        public required List<Guid> Customers = null!;
        public required Guid Supplier;
        public required List<(Guid Product, Guid Unit)> Products = null!;
        public required Guid ExpenseCategory;

        public static async Task<Rig> CreateAsync()
        {
            var conn = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
            await conn.OpenAsync();
            var c = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(conn).Options);
            await c.Database.EnsureCreatedAsync();
            var clock = new FixedClock(new DateTime(2026, 11, 27, 10, 0, 0, DateTimeKind.Utc));
            ICatalogRepository cat = new CatalogRepository(c); ISettingsRepository set = new SettingsRepository(c);
            IUnitOfWork uow = new UnitOfWork(c); var seq = new DocumentSequenceRepository(c);
            var sales = new SalesInvoiceRepository(c); var pur = new PurchaseInvoiceRepository(c);
            var pays = new PartyPaymentRepository(c); var stock = new StockRepository(c);
            var sret = new SalesReturnRepository(c); var exps = new ExpenseRepository(c);
            var cheques = new ChequeRepository(c);
            IAuditLogRepository audit = new AuditLogRepository(c);
            var catalog = new CatalogService(cat, uow);
            var settings = new SettingsService(set, uow);
            await settings.SetTrackInventoryAsync(true);
            await settings.SetAllowNegativeStockAsync(false);
            var salesSvc = new SalesInvoiceService(sales, pur, cat, stock, seq, pays, set, uow, clock, audit);
            var purSvc = new PurchaseInvoiceService(pur, cat, stock, seq, set, uow, clock);
            var paySvc = new PaymentService(pays, sales, pur, seq, uow, clock, audit);
            var sretSvc = new SalesReturnService(sret, sales, cat, stock, seq, pays, set, uow, clock, audit);
            var expSvc = new ExpenseService(exps, new ExpenseCategoryRepository(c), cat, seq, uow, clock, audit);
            var chequeSvc = new ChequeService(cheques, cat, paySvc, uow, clock, audit);
            var ledger = new PartyLedgerService(cat, sales, pur, pays, sret, new PurchaseReturnRepository(c));
            var treasury = new TreasuryJournalService(pays, exps);

            var wh = await catalog.CreateWarehouseAsync("الرئيسي");
            var cash = await catalog.CreatePaymentMethodAsync("نقدي");
            var unit = await catalog.CreateUnitAsync("قطعة");
            var customers = new List<Guid>();
            for (var i = 1; i <= 3; i++)
                customers.Add(await catalog.CreatePartyAsync($"C{i}", $"عميل {i}", PartyType.Customer));
            var supplier = await catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
            var products = new List<(Guid, Guid)>();
            for (var i = 1; i <= 4; i++)
            {
                var p = await catalog.CreateProductAsync($"P{i}", $"صنف {i}", unit);
                var pu = (await cat.GetProductWithUnitsAsync(p))!.Units.First().Id;
                products.Add((p, pu));
            }
            var expCat = await expSvc.AddCategoryAsync("عمومي");

            return new Rig
            {
                Ctx = c, Catalog = catalog, Sales = salesSvc, Purchases = purSvc, Payments = paySvc,
                SalesReturns = sretSvc, Expenses = expSvc, Cheques = chequeSvc,
                Ledger = ledger, Treasury = treasury,
                Warehouse = wh, Cash = cash, Customers = customers, Supplier = supplier,
                Products = products, ExpenseCategory = expCat,
            };
        }

        public async ValueTask DisposeAsync() => await Ctx.DisposeAsync();
    }

    private sealed class Model
    {
        // generation-side bookkeeping: what the random walker believes exists
        public Dictionary<Guid, long> Stock = new(); // product -> thousandths
        public List<(Guid InvoiceId, Guid CustomerId, long Total, bool Paid, List<(Guid LineId, Guid ProductId, long Qty)> Lines)> PostedSales = new();
        public List<Guid> PostedReturns = new();
        public List<(Guid Id, Guid PartyId)> PostedPayments = new();
        public List<Guid> PostedExpenses = new();
        public List<(Guid Id, Guid PartyId, long Amount)> PendingCheques = new();
        public Dictionary<Guid, long> Balance = new(); // customer -> piastres (debit-positive)
    }

    private static async Task RunSequenceAsync(int seed, int ops)
    {
        await using var rig = await Rig.CreateAsync();
        var rnd = new Random(seed);
        var model = new Model();
        var day = new DateOnly(2026, 11, 27);
        foreach (var c in rig.Customers) model.Balance[c] = 0;

        for (var step = 0; step < ops; step++)
        {
            var op = rnd.Next(100);
            try
            {
                if (op < 30) // purchase: stock in
                {
                    var (p, pu) = rig.Products[rnd.Next(rig.Products.Count)];
                    var qty = rnd.Next(1, 8);
                    var id = await rig.Purchases.CreateDraftAsync(new CreatePurchaseInvoiceInput(
                        day, rig.Supplier, null, rig.Warehouse, null, null,
                        [new InvoiceLineInput(p, pu, qty, rnd.Next(2, 40))]));
                    await rig.Purchases.PostAsync(id);
                    model.Stock[p] = model.Stock.GetValueOrDefault(p) + qty * 1000L;
                }
                else if (op < 60) // sale: only what the model says is on the shelf
                {
                    var sellable = rig.Products.Where(x => model.Stock.GetValueOrDefault(x.Product) >= 1000).ToList();
                    if (sellable.Count == 0) continue;
                    var (p, pu) = sellable[rnd.Next(sellable.Count)];
                    var qty = rnd.Next(1, (int)(model.Stock[p] / 1000) + 1);
                    var price = rnd.Next(5, 60);
                    var cust = rig.Customers[rnd.Next(rig.Customers.Count)];
                    var id = await rig.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
                        day, cust, null, rig.Warehouse, null, null,
                        [new InvoiceLineInput(p, pu, qty, price)]));
                    var paid = rnd.Next(2) == 0;
                    await rig.Sales.PostAsync(id, paid
                        ? new PostSalesOptions(FullCashPayment: true, PaymentMethodId: rig.Cash)
                        : new PostSalesOptions());
                    var total = qty * price * 100L;
                    model.Stock[p] -= qty * 1000L;
                    var lines = (await rig.Ctx.SalesInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == id)).Lines
                        .Select(l => (l.Id, l.ProductId, l.BaseQuantity.Thousandths)).ToList();
                    model.PostedSales.Add((id, cust, total, paid, lines));
                    if (!paid) model.Balance[cust] += total;
                }
                else if (op < 70) // sale return: credit, or cash when the customer is settled
                {
                    var candidates = model.PostedSales.ToList();
                    if (candidates.Count == 0) continue;
                    var sale = candidates[rnd.Next(candidates.Count)];
                    var line = sale.Lines[rnd.Next(sale.Lines.Count)];
                    var already = (await new SalesReturnRepository(rig.Ctx)
                        .GetReturnedBaseQuantityAsync(line.LineId)).Thousandths;
                    var remaining = line.Qty - already;
                    if (remaining < 1000) continue;
                    var qty = rnd.Next(1, (int)(remaining / 1000) + 1);
                    var retId = await rig.SalesReturns.CreateDraftAsync(new CreateSalesReturnInput(
                        day, sale.CustomerId, rig.Warehouse, sale.InvoiceId, null,
                        [new SalesReturnLineInput(line.LineId, line.ProductId, rig.Products.First(x => x.Product == line.ProductId).Unit, qty, null)]));
                    var cash = sale.Paid && model.Balance[sale.CustomerId] == 0 && rnd.Next(2) == 0;
                    await rig.SalesReturns.PostAsync(retId, new PostReturnOptions(
                        cash ? RefundMethod.CashRefund : RefundMethod.CreditBalance, "مرتجع عشوائي", rig.Cash));
                    model.PostedReturns.Add(retId);
                    model.Stock[line.ProductId] += qty * 1000L;
                    if (!cash)
                    {
                        var total = (await rig.Ctx.SalesReturns.SingleAsync(r => r.Id == retId)).Total.Piastres;
                        model.Balance[sale.CustomerId] -= total;
                    }
                }
                else if (op < 80) // receipt against open debt, sometimes allocated
                {
                    var debtors = model.Balance.Where(kv => kv.Value > 0).Select(kv => kv.Key).ToList();
                    if (debtors.Count == 0) continue;
                    var cust = debtors[rnd.Next(debtors.Count)];
                    var amount = Math.Max(1m, model.Balance[cust] / 100m / (rnd.Next(1, 3)));
                    var openInvoice = model.PostedSales
                        .Where(s => s.CustomerId == cust && !s.Paid)
                        .OrderBy(_ => rnd.Next()).FirstOrDefault();
                    var allocations = openInvoice.InvoiceId != Guid.Empty && rnd.Next(2) == 0
                        ? new List<AllocationInput> { new(DocumentKind.SalesInvoice, openInvoice.InvoiceId, Math.Min(amount, openInvoice.Total / 100m)) }
                        : (IReadOnlyList<AllocationInput>)[];
                    var id = await rig.Payments.CreateAsync(day, cust, PaymentDirection.Receipt,
                        allocations.Count > 0 ? allocations.Sum(a => a.Amount) : amount, rig.Cash, allocations);
                    model.PostedPayments.Add((id, cust));
                    model.Balance[cust] -= (long)((allocations.Count > 0 ? allocations.Sum(a => a.Amount) : amount) * 100);
                }
                else if (op < 86) // expense, occasionally voided
                {
                    var id = await rig.Expenses.RecordAsync(day, rig.ExpenseCategory, rnd.Next(10, 200), rig.Cash);
                    model.PostedExpenses.Add(id);
                }
                else if (op < 92) // cheque: record, then sometimes collect or bounce an existing one
                {
                    if (model.PendingCheques.Count > 0 && rnd.Next(2) == 0)
                    {
                        var ch = model.PendingCheques[rnd.Next(model.PendingCheques.Count)];
                        model.PendingCheques.Remove(ch);
                        if (rnd.Next(2) == 0)
                        {
                            await rig.Cheques.CollectAsync(ch.Id, rig.Cash);
                            model.Balance[ch.PartyId] -= ch.Amount;
                        }
                        else await rig.Cheques.BounceAsync(ch.Id, "مرتجع عشوائي");
                    }
                    else
                    {
                        var cust = rig.Customers[rnd.Next(rig.Customers.Count)];
                        var amount = (long)rnd.Next(50, 500) * 100;
                        var id = await rig.Cheques.RecordAsync(ChequeDirection.Incoming, cust,
                            rnd.Next(100000, 999999).ToString(), "بنك مصر", day.AddDays(7), amount / 100m);
                        model.PendingCheques.Add((id, cust, amount));
                    }
                }
                else // voids
                {
                    var which = rnd.Next(4);
                    if (which == 0 && model.PostedExpenses.Count > 0)
                    {
                        var id = model.PostedExpenses[rnd.Next(model.PostedExpenses.Count)];
                        model.PostedExpenses.Remove(id);
                        await rig.Expenses.VoidAsync(id, "إلغاء عشوائي");
                    }
                    else if (which == 1 && model.PostedPayments.Count > 0)
                    {
                        var p = model.PostedPayments[rnd.Next(model.PostedPayments.Count)];
                        model.PostedPayments.Remove(p);
                        var amount = (await rig.Ctx.PartyPayments.SingleAsync(x => x.Id == p.Id)).Amount.Piastres;
                        await rig.Payments.VoidAsync(p.Id, "إلغاء عشوائي");
                        model.Balance[p.PartyId] += amount;
                    }
                    else if (which == 2 && model.PostedReturns.Count > 0)
                    {
                        var id = model.PostedReturns[rnd.Next(model.PostedReturns.Count)];
                        model.PostedReturns.Remove(id);
                        var ret = await rig.Ctx.SalesReturns.Include(r => r.Lines).SingleAsync(r => r.Id == id);
                        await rig.SalesReturns.VoidAsync(id, "إلغاء عشوائي");
                        foreach (var l in ret.Lines) model.Stock[l.ProductId] -= l.BaseQuantity.Thousandths;
                        if (ret.RefundPaymentId is null)
                            model.Balance[ret.CustomerId] += ret.Total.Piastres;
                    }
                    else if (model.PostedSales.Count > 0)
                    {
                        var s = model.PostedSales[rnd.Next(model.PostedSales.Count)];
                        model.PostedSales.Remove(s);
                        await rig.Sales.VoidInvoiceWithPaymentsAsync(s.InvoiceId, "إلغاء عشوائي");
                        foreach (var l in s.Lines) model.Stock[l.ProductId] += l.Qty;
                        if (!s.Paid) model.Balance[s.CustomerId] -= s.Total;
                    }
                }
            }
            catch (DomainException)
            {
                // the walker may still propose an invalid op; the service refusing it IS the invariant holding
            }

            await AssertInvariantsAsync(rig);
        }
    }

    private static async Task AssertInvariantsAsync(Rig rig)
    {
        // 1. party balances = sum of their posted documents (independent recomputation)
        var parties = await rig.Ctx.Parties.ToListAsync();
        var openings = await rig.Ctx.PartyOpeningBalances.ToListAsync();
        var sales = await rig.Ctx.SalesInvoices.Where(i => i.Status == DocumentStatus.Posted).ToListAsync();
        var purchases = await rig.Ctx.PurchaseInvoices.Where(i => i.Status == DocumentStatus.Posted).ToListAsync();
        var sReturns = await rig.Ctx.SalesReturns.Where(r => r.Status == DocumentStatus.Posted).ToListAsync();
        var pReturns = await rig.Ctx.PurchaseReturns.Where(r => r.Status == DocumentStatus.Posted).ToListAsync();
        var payments = await rig.Ctx.PartyPayments.Where(p => p.Status == DocumentStatus.Posted).ToListAsync();
        var expenses = await rig.Ctx.Expenses.Where(e => e.Status == DocumentStatus.Posted).ToListAsync();

        foreach (var party in parties)
        {
            var expected = 0L;
            expected += openings.Where(o => o.PartyId == party.Id)
                .Sum(o => o.Side == BalanceSide.Debit ? o.Amount.Piastres : -o.Amount.Piastres);
            expected += sales.Where(i => i.CustomerId == party.Id).Sum(i => i.Total.Piastres);
            expected -= purchases.Where(i => i.SupplierId == party.Id).Sum(i => i.GrandTotal.Piastres);
            expected -= sReturns.Where(r => r.CustomerId == party.Id).Sum(r => r.Total.Piastres);
            expected += pReturns.Where(r => r.SupplierId == party.Id).Sum(r => r.Total.Piastres);
            expected += payments.Where(p => p.PartyId == party.Id)
                .Sum(p => p.Direction == PaymentDirection.Receipt ? -p.Amount.Piastres : p.Amount.Piastres);

            var actual = await rig.Ledger.GetBalanceAsync(party.Id);
            actual.Piastres.ShouldBe(expected, $"party {party.Code} balance");
        }

        // 2. treasury = receipts - disbursements - expenses, per method
        var methods = await rig.Ctx.PaymentMethods.ToListAsync();
        foreach (var method in methods)
        {
            var expected = payments.Where(p => p.PaymentMethodId == method.Id)
                    .Sum(p => p.Direction == PaymentDirection.Receipt ? p.Amount.Piastres : -p.Amount.Piastres)
                - expenses.Where(e => e.PaymentMethodId == method.Id).Sum(e => e.Amount.Piastres);
            var actual = await rig.Treasury.GetBalanceAsync(method.Id);
            actual.Piastres.ShouldBe(expected, $"treasury {method.Name}");
        }

        // 3. stock quantity = movement sums; 4. stock value never negative
        var allMovements = await rig.Ctx.StockMovements.ToListAsync();
        foreach (var g in allMovements.GroupBy(m => (m.ProductId, m.WarehouseId)))
        {
            var position = StockLedger.Replay(g.OrderBy(m => m.Date).ThenBy(m => m.CreatedAt));
            position.QuantityOnHand.Thousandths.ShouldBe(g.Sum(m => m.BaseQuantity.Thousandths));
            position.StockValue.Piastres.ShouldBeGreaterThanOrEqualTo(0);
        }

        // 5. no voucher number gaps (voided documents keep their numbers, so 1..max complete)
        static void AssertNoGaps(IEnumerable<string?> numbers, string kind)
        {
            var ns = numbers.Where(n => n is not null).Select(n => int.Parse(n!)).OrderBy(n => n).ToList();
            ns.Distinct().Count().ShouldBe(ns.Count, $"{kind} duplicate numbers");
            for (var i = 0; i < ns.Count; i++)
                ns[i].ShouldBe(i + 1, $"{kind} numbering gap");
        }
        AssertNoGaps((await rig.Ctx.SalesInvoices.ToListAsync()).Select(i => i.Number), "sales");
        AssertNoGaps((await rig.Ctx.PurchaseInvoices.ToListAsync()).Select(i => i.Number), "purchases");
        AssertNoGaps(payments.Concat(await rig.Ctx.PartyPayments.Where(p => p.Status != DocumentStatus.Posted).ToListAsync())
            .Select(p => p.Number), "payments");
        AssertNoGaps((await rig.Ctx.SalesReturns.ToListAsync()).Select(r => r.Number), "sales returns");
        AssertNoGaps((await rig.Ctx.Expenses.ToListAsync()).Select(e => e.Number), "expenses");

        // 6. voided documents contribute nothing: no statement entry points at a voided document
        var voidedIds = (await rig.Ctx.SalesInvoices.Where(i => i.Status == DocumentStatus.Voided).Select(i => i.Id).ToListAsync())
            .Concat(await rig.Ctx.PartyPayments.Where(p => p.Status == DocumentStatus.Voided).Select(p => p.Id).ToListAsync())
            .Concat(await rig.Ctx.SalesReturns.Where(r => r.Status == DocumentStatus.Voided).Select(r => r.Id).ToListAsync())
            .ToHashSet();
        foreach (var party in parties)
        {
            var statement = await rig.Ledger.GetStatementAsync(party.Id);
            statement.Entries.ShouldAllBe(e => e.DocumentId == null || !voidedIds.Contains(e.DocumentId.Value));
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(42)]
    [InlineData(99)]
    [InlineData(1234)]
    public async Task Random_sequences_preserve_every_invariant(int seed) =>
        await RunSequenceAsync(seed, 100);
}
