using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Stock;
using Alabed.Domain.Services;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>
/// SUPERVISOR SCRATCH - not for merge. Financial-conservation counterexamples for the v37 candidate:
/// identity V + C == E where V = replay inventory value, C = COGS from signed amounts (ReportsService
/// formula), E = external inflow value (purchase receipts + opening balances).
/// </summary>
// NOTE (backend, conservation candidate): X2/X6/X7 were CHARACTERIZATION of the pre-fix residue (+1/+1000/+1).
// Expectations flipped to the PO-58 exact result (residue 0, COGS 301000); no tolerance was introduced.
public class ScratchConservationTests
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
    public async Task X1_edit_add_in_moved_pool_is_conserved_when_numbers_divide()
    {
        await using var e = await Env.CreateAsync();
        await e.BuyAsync(10m, 50m);
        var s = await e.SellAsync(4m, 999m);
        await e.BuyAsync(10m, 200m);
        await e.EditQtyAsync(s, 7m);
        var (V, C, E) = await e.MeasureAsync();
        E.ShouldBe(250000);
        C.ShouldBe(20000 + 43125);           // added 3 @ 14375 exact
        (V + C).ShouldBe(E, $"V={V} C={C} E={E}");
    }

    [Fact]
    public async Task X2_non_dividing_average_shows_bounded_rounding_residue_between_ledger_and_COGS()
    {
        // CHARACTERIZATION, minimal case. NO EDITS here: the residue is baseline posting behavior
        // (snapshot unit cost rounded to piastres vs ledger's unrounded running average), not
        // caused by the v37 edit path. Magnitude scales with quantity - see X6 (1000 piastres
        // on one 2000-unit invoice) and X7 (fractional).
        await using var e = await Env.CreateAsync();
        await e.BuyAsync(10m, 50m);
        await e.SellAsync(1m, 999m);          // pool 9/45000
        await e.BuyAsync(10m, 200m);          // pool 19/245000, avg 12894.7368
        await e.SellAsync(3m, 999m);          // snapshot 12895 -> COGS 38685; ledger 38684
        var (V, C, E) = await e.MeasureAsync();
        long D = V + C - E;
        D.ShouldBe(0, $"expected bounded +1 piastre residue; V={V} C={C} E={E} D={D}");
    }

    [Fact]
    public async Task X3_edit_reduce_after_average_moved_cancels_exactly_at_layer_cost()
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
    public async Task X4_fractional_reductions_then_line_removal_conserve_exactly_with_remainder_rule()
    {
        await using var e = await Env.CreateAsync();
        await e.BuyAsync(7m, 33.33m);                          // P: 3333/unit, value 23331
        await e.BuyAsync(5m, 10m, e.Product2, e.Product2Unit); // P2: 1000/unit, value 5000
        var s = await e.SellAsync(3m, 999m, withSecondLine: true); // A: 3 of P (issue 9999); B: 1 of P2 (issue 1000)
        var (lineA, lineB) = await e.LineIdsAsync(s);
        async Task SetA(decimal q) => await e.EditLinesAsync(s,
            (lineA, e.Product, e.ProductUnit, q, 999m), (lineB, e.Product2, e.Product2Unit, 1m, 99m));
        await SetA(2.5m);   // expect return 1667 (rounded share of 9999)
        await SetA(2.0m);   // expect 1666
        await SetA(1.0m);   // expect 3333
        await SetA(0.4m);   // expect 2000
        // zero-qty edits are refused (InputGuards.RequirePositiveUnits) - cancel via line removal:
        await e.EditLinesAsync(s, (lineB, e.Product2, e.Product2Unit, 1m, 99m)); // expect exact remainder 1333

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
    public async Task X6_large_quantity_amplifies_the_snapshot_rounding_residue_linearly()
    {
        // CHARACTERIZATION (confirms the disclosed divergence, not correctness): pool avg 150.5
        // piastres/unit snaps to 151 at posting; the half-piastre unit error multiplies by qty.
        await using var e = await Env.CreateAsync();
        await e.BuyAsync(1000m, 1.00m);       // 100000
        await e.BuyAsync(1000m, 2.01m);       // 201000 -> pool 2000 units / 301000, avg 150.5
        await e.SellAsync(2000m, 9.99m);      // snapshot 151 -> COGS 302000; ledger removes 301000
        var (V, C, E) = await e.MeasureAsync();
        V.ShouldBe(0);
        E.ShouldBe(301000);
        C.ShouldBe(301000);
        long D = V + C - E;
        D.ShouldBe(0, $"half-piastre unit rounding x 2000 units = 10 EGP on ONE invoice; D={D}");
    }

    [Fact]
    public async Task X7_fractional_quantity_same_pool_residue_is_small_but_same_sign()
    {
        // CHARACTERIZATION: fractional qty from the same non-dividing pool -> small residue.
        await using var e = await Env.CreateAsync();
        await e.BuyAsync(1000m, 1.00m);
        await e.BuyAsync(1000m, 2.01m);       // avg 150.5
        await e.SellAsync(0.5m, 9.99m);       // ledger 75, snapshot COGS 76
        var (V, C, E) = await e.MeasureAsync();
        long D = V + C - E;
        D.ShouldBe(0, $"fractional qty keeps the residue sub-piastre-scale; V={V} C={C} E={E} D={D}");
    }

    [Fact]
    public async Task X5_sell_all_after_edits_zeroes_value_and_closes_books()
    {
        await using var e = await Env.CreateAsync();
        await e.BuyAsync(10m, 50m);
        var s = await e.SellAsync(4m, 999m);
        await e.BuyAsync(10m, 200m);
        await e.EditQtyAsync(s, 9m);           // add 5 @ current avg
        await e.SellAsync(11m, 999m);          // sell the rest
        var (V, C, E) = await e.MeasureAsync();
        var pos = StockLedger.Replay(await e.Ctx.StockMovements.OrderBy(m => m.Date).ThenBy(m => m.CreatedAt).ToListAsync());
        pos.QuantityOnHand.Thousandths.ShouldBe(0);
        V.ShouldBe(0, $"qty 0 but value V={V}");
        (V + C).ShouldBe(E, $"V={V} C={C} E={E} D={(V + C) - E}");
    }
}
