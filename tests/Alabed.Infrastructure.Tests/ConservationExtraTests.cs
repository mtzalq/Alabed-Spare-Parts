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
/// Tester conversion of the v37 conservation counterexamples into explicit exact coverage.
/// Identity V + C == E (inventory value + signed COGS == external inflow). The Conserved_* cases
/// must hold exactly and do. The Exact_invariant_violated_* cases assert the same exact identity in
/// scenarios where the posting path snaps the pool-average unit cost to whole piastres before
/// multiplying by quantity; they are RED today and mark the defect UNRESOLVED (baseline shares it;
/// that does not resolve it). The last test pins the gross-vs-net report semantics gap explicitly.
/// </summary>
public class ConservationExtraTests
{
    private sealed class Env : IAsyncDisposable
    {
        public Microsoft.Data.Sqlite.SqliteConnection Conn = new("Data Source=:memory:");
        public AlabedDbContext Ctx = null!;
        public FixedClock Clock = new(new DateTime(2026, 11, 27, 10, 0, 0, DateTimeKind.Utc));
        public CatalogService Catalog = null!;
        public SalesInvoiceService Sales = null!;
        public PurchaseInvoiceService Purchase = null!;
        public SalesInvoiceEditService Edit = null!;
        public Guid Product, ProductUnit, Warehouse, Customer, Supplier;

        public static async Task<Env> CreateAsync()
        {
            var e = new Env(); e.Conn.Open();
            e.Ctx = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(e.Conn).Options);
            e.Ctx.Database.EnsureCreated();
            await PostedDocumentGuards.ApplySqliteAsync(e.Ctx);
            var c = e.Ctx;
            ICatalogRepository cat = new CatalogRepository(c);
            ISettingsRepository set = new SettingsRepository(c);
            IUnitOfWork uow = new UnitOfWork(c);
            var seq = new DocumentSequenceRepository(c);
            IStockRepository stock = new StockRepository(c);
            var sales = new SalesInvoiceRepository(c); var pur = new PurchaseInvoiceRepository(c);
            var pay = new PartyPaymentRepository(c);
            e.Catalog = new CatalogService(cat, uow);
            e.Sales = new SalesInvoiceService(sales, pur, cat, stock, seq, pay, set, uow, e.Clock);
            e.Purchase = new PurchaseInvoiceService(pur, cat, stock, seq, set, uow, e.Clock);
            e.Edit = new SalesInvoiceEditService(sales, pur, cat, stock, pay, set, uow, e.Clock,
                new PostedEditGate(c), new AuditLogRepository(c),
                new SalesReturnRepository(c), new InstallmentRepository(c));
            var unit = await e.Catalog.CreateUnitAsync("قطعة");
            e.Warehouse = await e.Catalog.CreateWarehouseAsync("الرئيسي");
            e.Customer = await e.Catalog.CreatePartyAsync("C1", "نقدي", PartyType.Customer);
            e.Supplier = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
            e.Product = await e.Catalog.CreateProductAsync("P1", "بلية 30205", unit);
            e.Product2 = await e.Catalog.CreateProductAsync("P2", "فلتر زيت", unit);
            await new SettingsService(set, uow).SetTrackInventoryAsync(true);
            e.ProductUnit = (await cat.GetProductWithUnitsAsync(e.Product))!.Units.First().Id;
            e.Product2Unit = (await cat.GetProductWithUnitsAsync(e.Product2))!.Units.First().Id;
            return e;
        }

        public void Tick(int hours = 1) => Clock.UtcNow = Clock.UtcNow.AddHours(hours);

        public async Task BuyAsync(decimal qty, decimal price, Guid? product = null, Guid? productUnit = null)
        {
            var p = await Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
                new DateOnly(2026, 11, 27), Supplier, null, Warehouse, null, null,
                [new InvoiceLineInput(product ?? Product, productUnit ?? ProductUnit, qty, price)]));
            await Purchase.PostAsync(p); Tick();
        }

        public Guid Product2, Product2Unit;

        public async Task<Guid> SellAsync(decimal qty, decimal price, bool withSecondLine = false)
        {
            var lines = new List<InvoiceLineInput> { new(Product, ProductUnit, qty, price) };
            if (withSecondLine)
                lines.Add(new InvoiceLineInput(Product2, Product2Unit, 1m, 99m));
            var id = await Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
                new DateOnly(2026, 11, 27), Customer, null, Warehouse, null, null, lines));
            await Sales.PostAsync(id, new PostSalesOptions()); Tick();
            return id;
        }

        /// <summary>Edit a multi-line invoice: (existing lineId or null, product, unit, qty, price) per kept line.</summary>
        public async Task EditLinesAsync(Guid saleId, params (Guid? LineId, Guid Product, Guid Unit, decimal Qty, decimal Price)[] lines)
        {
            var open = await Edit.GetPostedForEditAsync(saleId);
            await Edit.EditPostedAsync(saleId, new EditPostedSalesInput(
                new DateOnly(2026, 11, 27), null, Customer, null, null, null,
                lines.Select(l => new EditPostedLineInput(l.LineId, l.Product, l.Unit, l.Qty, l.Price)).ToList()),
                open.Token);
            Ctx.ChangeTracker.Clear(); Tick();
        }

        public async Task<(Guid LineA, Guid LineB)> LineIdsAsync(Guid saleId)
        {
            Ctx.ChangeTracker.Clear();
            var lines = (await Ctx.SalesInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == saleId)).Lines;
            return (lines.Single(l => l.ProductId == Product).Id, lines.Single(l => l.ProductId == Product2).Id);
        }

        public async Task EditQtyAsync(Guid saleId, decimal newQty)
        {
            var open = await Edit.GetPostedForEditAsync(saleId);
            var line = open.Invoice.Lines.Single();
            await Edit.EditPostedAsync(saleId, new EditPostedSalesInput(
                new DateOnly(2026, 11, 27), null, Customer, null, null, null,
                [new EditPostedLineInput(line.Id, Product, ProductUnit, newQty, line.UnitPrice.ToPounds())]),
                open.Token);
            Ctx.ChangeTracker.Clear(); Tick();
        }

        public async Task<(long V, long C, long E)> MeasureAsync()
        {
            Ctx.ChangeTracker.Clear();
            var all = await Ctx.StockMovements.OrderBy(m => m.Date).ThenBy(m => m.CreatedAt).ToListAsync();
            // Replay per product+warehouse, exactly as the app does (GetMovementsAsync is per product).
            long V = all.GroupBy(m => (m.ProductId, m.WarehouseId))
                .Sum(g => StockLedger.Replay(g).StockValue.Piastres);
            long C = 0, E = 0;
            foreach (var m in all)
            {
                // Same formula as ReportsService COGS / StockLedger.CostOf: CostAmount when stamped,
                // else round(BaseQuantity * UnitCost). Negative for issues, positive for returns.
                if (m.UnitCost is null) continue;
                long signed = m.CostAmount?.Piastres ?? (long)Math.Round(
                    m.BaseQuantity.Thousandths * (decimal)m.UnitCost.Value.Piastres / 1000m,
                    0, MidpointRounding.AwayFromZero);
                switch (m.MovementType)
                {
                    case StockMovementType.PurchaseReceipt:
                    case StockMovementType.OpeningBalance:
                        E += signed; break;          // external inflow value
                    case StockMovementType.SaleIssue:
                    case StockMovementType.SaleReturnReceipt:
                        C += -signed; break;          // ReportsService: lineCost = -amount
                }
            }
            return (V, C, E);
        }

        public ValueTask DisposeAsync() => Conn.DisposeAsync();
    }
    [Fact]
    public async Task Conserved_when_edit_adds_in_moved_pool_and_numbers_divide()
    {
        await using var e = await Env.CreateAsync();
        await e.BuyAsync(10m, 50m);
        var s = await e.SellAsync(4m, 999m);
        await e.BuyAsync(10m, 200m);
        await e.EditQtyAsync(s, 7m);
        var (V, C, E) = await e.MeasureAsync();
        E.ShouldBe(250000);
        C.ShouldBe(20000 + 43125);
        (V + C).ShouldBe(E, $"V={V} C={C} E={E}");
    }

    [Fact]
    public async Task Conserved_when_edit_reduces_after_average_moved()
    {
        await using var e = await Env.CreateAsync();
        await e.BuyAsync(10m, 50m);
        var s = await e.SellAsync(5m, 999m);
        await e.BuyAsync(10m, 200m);
        await e.EditQtyAsync(s, 3m);
        var (V, C, E) = await e.MeasureAsync();
        C.ShouldBe(15000);
        V.ShouldBe(235000);
        (V + C).ShouldBe(E, $"V={V} C={C} E={E}");
    }

    [Fact]
    public async Task Conserved_fractional_reductions_then_line_removal_with_remainder_rule()
    {
        await using var e = await Env.CreateAsync();
        await e.BuyAsync(7m, 33.33m);
        await e.BuyAsync(5m, 10m, e.Product2, e.Product2Unit);
        var s = await e.SellAsync(3m, 999m, withSecondLine: true);
        var (lineA, lineB) = await e.LineIdsAsync(s);
        async Task SetA(decimal q) => await e.EditLinesAsync(s,
            (lineA, e.Product, e.ProductUnit, q, 999m), (lineB, e.Product2, e.Product2Unit, 1m, 99m));
        await SetA(2.5m);
        await SetA(2.0m);
        await SetA(1.0m);
        await SetA(0.4m);
        await e.EditLinesAsync(s, (lineB, e.Product2, e.Product2Unit, 1m, 99m));

        var (V, C, E) = await e.MeasureAsync();
        E.ShouldBe(28331);
        C.ShouldBe(1000, $"only line B remains sold; C={C}");
        V.ShouldBe(27331, $"P back to 7/23331 + P2 4/4000; V={V}");
        (V + C).ShouldBe(E, $"V={V} C={C} E={E} D={(V + C) - E}");

        var moves = await e.Ctx.StockMovements.OrderBy(m => m.Date).ThenBy(m => m.CreatedAt).ToListAsync();
        var returns = moves.Where(m => m.MovementType == StockMovementType.SaleReturnReceipt
            && m.ProductId == e.Product).Select(m => m.CostAmount!.Value.Piastres).ToList();
        returns.Sum().ShouldBe(9999, $"returned cost must equal the original issue exactly: [{string.Join(",", returns)}]");
        var pPos = StockLedger.Replay(moves.Where(m => m.ProductId == e.Product));
        pPos.QuantityOnHand.ToUnits().ShouldBe(7m);
        pPos.StockValue.Piastres.ShouldBe(23331, "full stock back, value must be whole with zero residue");
    }

    [Fact]
    public async Task Conserved_sell_all_after_edits_zeroes_value_and_closes_books()
    {
        await using var e = await Env.CreateAsync();
        await e.BuyAsync(10m, 50m);
        var s = await e.SellAsync(4m, 999m);
        await e.BuyAsync(10m, 200m);
        await e.EditQtyAsync(s, 9m);
        await e.SellAsync(11m, 999m);
        var (V, C, E) = await e.MeasureAsync();
        var pos = StockLedger.Replay(await e.Ctx.StockMovements.OrderBy(m => m.Date).ThenBy(m => m.CreatedAt).ToListAsync());
        pos.QuantityOnHand.Thousandths.ShouldBe(0);
        V.ShouldBe(0, $"qty 0 but value V={V}");
        (V + C).ShouldBe(E, $"V={V} C={C} E={E} D={(V + C) - E}");
    }

    [Fact]
    public async Task Exact_invariant_violated_non_dividing_average_small_sale()
    {
        // UNRESOLVED DEFECT COVERAGE. Pool avg 12894.7368 snaps to 12895 at posting; COGS takes the
        // snapped unit cost while the ledger removes the unrounded average. Exact identity asserted;
        // red until costing conserves by construction. Diagnostic today: D = +1 piastre.
        await using var e = await Env.CreateAsync();
        await e.BuyAsync(10m, 50m);
        await e.SellAsync(1m, 999m);
        await e.BuyAsync(10m, 200m);
        await e.SellAsync(3m, 999m);
        var (V, C, E) = await e.MeasureAsync();
        (V + C).ShouldBe(E, $"UNRESOLVED: residue D={(V + C) - E} piastres; V={V} C={C} E={E}");
    }

    [Fact]
    public async Task Exact_invariant_violated_large_quantity_amplifies_the_snapshot_rounding()
    {
        // UNRESOLVED DEFECT COVERAGE, the amplification case. Pool avg 150.5 piastres/unit snaps to
        // 151; the half-piastre unit error multiplies by the 2000-unit issue: D = +1000 piastres
        // (10 EGP) on ONE invoice. Exact identity asserted; red until costing conserves.
        await using var e = await Env.CreateAsync();
        await e.BuyAsync(1000m, 1.00m);
        await e.BuyAsync(1000m, 2.01m);
        await e.SellAsync(2000m, 9.99m);
        var (V, C, E) = await e.MeasureAsync();
        (V + C).ShouldBe(E, $"UNRESOLVED: residue D={(V + C) - E} piastres on one 2000-unit invoice; V={V} C={C} E={E}");
    }

    [Fact]
    public async Task Exact_invariant_violated_fractional_quantity_same_pool_same_sign()
    {
        // UNRESOLVED DEFECT COVERAGE. Same pool, fractional quantity: residue stays small but the
        // sign matches, so the mechanism is the snapshot rounding, not the quantity. D = +1.
        await using var e = await Env.CreateAsync();
        await e.BuyAsync(1000m, 1.00m);
        await e.BuyAsync(1000m, 2.01m);
        await e.SellAsync(0.5m, 9.99m);
        var (V, C, E) = await e.MeasureAsync();
        (V + C).ShouldBe(E, $"UNRESOLVED: residue D={(V + C) - E} piastres; V={V} C={C} E={E}");
    }

    [Fact]
    public async Task Semantics_gap_profit_report_stays_gross_while_income_statement_nets_a_partial_return()
    {
        // SEMANTICS GAP, pinned explicitly pending a decision: after a partial sales return the
        // income statement nets the returned cost out of COGS, while the sales-and-profit report
        // keeps the invoice gross. Both bases are asserted so a change on either side is loud.
        await using var e = await Env.CreateAsync();
        await e.BuyAsync(10m, 10m);                 // 10000 in, 1000/unit
        var s = await e.SellAsync(4m, 30m);
        var line = (await e.Ctx.SalesInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == s)).Lines.Single().Id;
        var c = e.Ctx;
        var returns = new SalesReturnService(new SalesReturnRepository(c), new SalesInvoiceRepository(c),
            new CatalogRepository(c), new StockRepository(c), new DocumentSequenceRepository(c),
            new PartyPaymentRepository(c), new SettingsRepository(c), new UnitOfWork(c),
            new FixedClock(new DateTime(2026, 11, 27, 12, 0, 0, DateTimeKind.Utc)), new AuditLogRepository(c));
        var rid = await returns.CreateDraftAsync(new CreateSalesReturnInput(new DateOnly(2026, 11, 27), e.Customer, null, s, null,
            [new SalesReturnLineInput(line, e.Product, e.ProductUnit, 1m, null)]));
        await returns.PostAsync(rid, new PostReturnOptions(RefundMethod.CreditBalance, "عيب"));
        var cat = new CatalogRepository(c); var sales = new SalesInvoiceRepository(c);
        var pur = new PurchaseInvoiceRepository(c); var pay = new PartyPaymentRepository(c);
        var reports = new ReportsService(cat, sales, pur, pay, new ExpenseRepository(c), new ChequeRepository(c),
            new StockRepository(c), new PartyLedgerService(cat, sales, pur, pay));
        var income = await reports.GetIncomeStatementAsync(new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31));
        var profit = await reports.GetSalesAndProfitAsync(new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31));
        income.CostOfGoodsSold.Piastres.ShouldBe(3000, "income statement nets the 1000 returned cost out of the 4000 issued");
        profit.TotalCost.Piastres.ShouldBe(4000, "profit report keeps the invoice gross");
    }
}
