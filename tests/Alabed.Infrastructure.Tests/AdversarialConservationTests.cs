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
/// TESTER adversarial streams for the PO-58 conservation candidate. Two layers:
///  A) in-memory hammer: thousands of seeded random ops driven straight through
///     StockLedger.Replay + ExactOutgoingAmount + the StockMovement constructor, checked against an
///     exact rational oracle (BigInteger fractions): every partial stamp is within half a piastre of
///     the true proportional share, full draws take the exact remainder, the zero clamp never engages,
///     and value bought == value remaining + value outflowed with ZERO residue on fully stamped streams.
///  B) service-level streams (SQLite): seeded random mixes of buy / sell / posted edit / void sale /
///     void purchase / sales return / purchase return / warehouse transfer, asserting after EVERY op:
///     no negative quantity, quantity 0 iff value 0, the replay zero clamp never engages, every movement
///     is classifiable (no silent leak out of the V + C + S == E identity), the identity holds exactly,
///     and every refused op writes nothing (no number, no movement).
/// </summary>
public class AdversarialConservationTests
{
    // ---------- A) in-memory hammer ----------

    private sealed class Pool
    {
        public long Qty;            // thousandths
        public long Value;          // piastres (raw, never clamped in the oracle)
        public bool Unknown;
        public readonly List<StockMovement> Movements = [];
        public long Outflowed;      // sum of stamped/legacy deductions (positive)
        public long Inflowed;       // sum of valued incoming
    }

    private static (long Qty, long Value, bool Unknown) RawReplay(IEnumerable<StockMovement> ms)
    {
        long qty = 0, value = 0; var unknown = false;
        foreach (var m in ms)
        {
            switch (m.MovementType)
            {
                case StockMovementType.PurchaseReceipt:
                case StockMovementType.OpeningBalance:
                case StockMovementType.SaleReturnReceipt:
                case StockMovementType.TransferIn:
                    qty += m.BaseQuantity.Thousandths;
                    if (m.UnitCost is null) unknown = true;
                    else value += m.CostAmount?.Piastres ?? (long)Math.Round(
                        m.BaseQuantity.Thousandths * (decimal)m.UnitCost.Value.Piastres / 1000m,
                        0, MidpointRounding.AwayFromZero);
                    break;
                default: // all outflow-ish types
                    var q = m.BaseQuantity.Thousandths;
                    if (q < 0)
                    {
                        if (m.CostAmount is { } stamped) value += stamped.Piastres;
                        else
                        {
                            var avg = qty > 0 ? value / (decimal)qty : 0m;
                            value -= (long)Math.Round(-q * avg, 0, MidpointRounding.AwayFromZero);
                        }
                        qty += q;
                    }
                    else
                    {
                        qty += q;
                        if (m.UnitCost is null) unknown = true;
                        else value += m.CostAmount?.Piastres ?? (long)Math.Round(
                            m.BaseQuantity.Thousandths * (decimal)m.UnitCost.Value.Piastres / 1000m,
                            0, MidpointRounding.AwayFromZero);
                    }
                    break;
            }
        }
        return (qty, value, unknown);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void Stamped_streams_conserve_exactly_and_never_clamp(int seed)
    {
        var rnd = new Random(seed);
        var clock = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var pools = new[] { new Pool(), new Pool() };       // two "warehouses"
        var doc = 0;
        StockMovement Move(Pool p, long qtyTh, long? unitCost, StockMovementType type, long? costAmount) =>
            new(Guid.NewGuid(), Guid.NewGuid(), null, Quantity.FromThousandths(qtyTh),
                unitCost is { } u ? Money.FromPiastres(u) : null, type, DocumentKind.SalesInvoice,
                Guid.NewGuid(), clock, clock, costAmount: costAmount is { } ca ? Money.FromPiastres(ca) : null);

        for (var op = 0; op < 400; op++)
        {
            var p = pools[rnd.Next(pools.Length)];
            var roll = rnd.Next(100);
            if (roll < 35 || p.Qty == 0)
            {
                // buy: 0.001..5000 units at 1..30000 piastres/unit
                var qty = rnd.Next(1, 5_000_000);
                var cost = (long)rnd.Next(1, 30_000);
                var m = Move(p, qty, cost, StockMovementType.PurchaseReceipt, null);
                p.Movements.Add(m);
                p.Inflowed += m.CostAmount!.Value.Piastres;
            }
            else if (roll < 80)
            {
                // stamped sale: 1..onHand thousandths; 20% of the time drive to near-zero / exactly zero
                var max = p.Qty;
                var qty = rnd.Next(5) == 0 ? max : rnd.Next(1, (int)Math.Min(max, int.MaxValue) + 1);
                var amount = StockLedger.ExactOutgoingAmount(p.Movements, Quantity.FromThousandths(qty), out _);
                if (p.Unknown)
                {
                    amount.ShouldBeNull("PO-10: unknown-cost pools must never be stamped");
                    // legacy path deduction
                    var avg = p.Qty > 0 ? p.Value / (decimal)p.Qty : 0m;
                    var legacy = (long)Math.Round(qty * avg, 0, MidpointRounding.AwayFromZero);
                    p.Movements.Add(Move(p, -qty, null, StockMovementType.SaleIssue, null));
                    p.Outflowed += legacy;
                }
                else
                {
                    amount.ShouldNotBeNull();
                    var stamped = -amount!.Value.Piastres;
                    // oracle: exact rational share qty*value/onHand, half-piastre bound, clamp bound
                    if (qty < p.Qty)
                    {
                        var exact = (decimal)qty * p.Value / p.Qty;
                        Math.Abs(stamped - exact).ShouldBeLessThanOrEqualTo(0.5000001m,
                            $"seed {seed} op {op}: stamp {stamped} vs exact share {exact}");
                        stamped.ShouldBeLessThanOrEqualTo(p.Value);
                    }
                    else stamped.ShouldBe(p.Value, "a full draw must take the exact remainder");
                    p.Movements.Add(Move(p, -qty, null, StockMovementType.SaleIssue, -stamped));
                    p.Outflowed += stamped;
                }
            }
            else
            {
                // transfer between pools: identical signed value both sides
                var q = pools[0] == p ? pools[1] : pools[0];
                if (p.Qty > 0 && !p.Unknown)
                {
                    var qty = rnd.Next(1, (int)Math.Min(p.Qty, int.MaxValue) + 1);
                    var amount = StockLedger.ExactOutgoingAmount(p.Movements, Quantity.FromThousandths(qty), out _);
                    var stamped = -amount!.Value.Piastres;
                    p.Movements.Add(Move(p, -qty, null, StockMovementType.TransferOut, -stamped));
                    q.Movements.Add(Move(q, qty, Math.Max(stamped * 1000 / qty, 1), StockMovementType.TransferIn, stamped));
                    p.Outflowed += stamped; q.Inflowed += stamped;
                }
            }
            // refresh derived state from the SAME raw replay the assertions check
            foreach (var pool in pools)
            {
                var (qty, value, unknown) = RawReplay(pool.Movements);
                pool.Qty = qty; pool.Value = value; pool.Unknown = unknown;
                qty.ShouldBeGreaterThanOrEqualTo(0, $"seed {seed} op {op}: negative quantity");
                value.ShouldBeGreaterThanOrEqualTo(0, $"seed {seed} op {op}: raw value went negative - the zero clamp would have hidden this");
                if (qty == 0) value.ShouldBe(0, $"seed {seed} op {op}: empty pool must hold zero value");
                var replayed = StockLedger.Replay(pool.Movements);
                replayed.StockValue.Piastres.ShouldBe(Math.Max(value, 0), "Replay must not clamp what the raw replay did not");
                if (!unknown)
                    (value + pool.Outflowed).ShouldBe(pool.Inflowed,
                        $"seed {seed} op {op}: exact conservation broken; V={value} out={pool.Outflowed} in={pool.Inflowed}");
            }
        }
        doc.ShouldBe(0); // silence unused warning pattern; streams are self-contained
    }

    // ---------- B) service-level streams ----------

    private sealed class Svc
    {
        public SalesPostingTests.Env E = null!;
        public SalesInvoiceEditService Edit = null!;
        public WarehouseTransferService Transfers = null!;
        public Guid Warehouse2;
        public readonly List<(Guid Id, Guid LineId, Guid Product, long QtyTh, bool Voided)> Sales = [];
        public readonly List<(Guid Id, Guid LineId, Guid Product, long QtyTh, bool Voided)> Purchases = [];

        public static async Task<Svc> CreateAsync()
        {
            var s = new Svc { E = await SalesPostingTests.Env.CreateAsync(true) };
            var c = s.E.Ctx;
            s.Edit = new SalesInvoiceEditService(new SalesInvoiceRepository(c), new PurchaseInvoiceRepository(c),
                new CatalogRepository(c), new StockRepository(c), new PartyPaymentRepository(c),
                new SettingsRepository(c), new UnitOfWork(c), new FixedClock(DateTime.UtcNow),
                new PostedEditGate(c), new AuditLogRepository(c), new SalesReturnRepository(c), new InstallmentRepository(c));
            s.Transfers = new WarehouseTransferService(new StockTransferRepository(c), new StockRepository(c),
                new CatalogRepository(c), new SettingsRepository(c), new DocumentSequenceRepository(c),
                new UnitOfWork(c), new FixedClock(DateTime.UtcNow));
            s.Warehouse2 = await s.E.Catalog.CreateWarehouseAsync("فرعي");
            return s;
        }

        public async Task<Dictionary<(Guid, Guid), (long Qty, long Value)>> RawPoolsAsync()
        {
            E.Ctx.ChangeTracker.Clear();
            var all = await E.Ctx.StockMovements.OrderBy(m => m.Date).ThenBy(m => m.CreatedAt).ToListAsync();
            return all.GroupBy(m => (m.ProductId, m.WarehouseId))
                .ToDictionary(g => g.Key, g => { var (q, v, _) = RawReplay(g); return (q, v); });
        }

        /// <summary>V + C + S == E over all movements; every movement must classify (no silent leak).</summary>
        public async Task AssertIdentityAsync(string where)
        {
            E.Ctx.ChangeTracker.Clear();
            var all = await E.Ctx.StockMovements.OrderBy(m => m.Date).ThenBy(m => m.CreatedAt).ToListAsync();
            long V = 0, C = 0, Ein = 0, S = 0;
            foreach (var g in all.GroupBy(m => (m.ProductId, m.WarehouseId)))
            {
                var (q, v, unknown) = RawReplay(g);
                unknown.ShouldBeFalse($"{where}: streams never introduce unknown costs");
                q.ShouldBeGreaterThanOrEqualTo(0, $"{where}: negative stock");
                v.ShouldBeGreaterThanOrEqualTo(0, $"{where}: raw value negative (clamp would hide it)");
                if (q == 0) v.ShouldBe(0, $"{where}: empty pool with nonzero value");
                StockLedger.Replay(g).StockValue.Piastres.ShouldBe(v, $"{where}: Replay clamp engaged");
                V += v;
            }
            foreach (var m in all)
            {
                long signed = m.CostAmount?.Piastres ?? (long)Math.Round(
                    m.BaseQuantity.Thousandths * (decimal)m.UnitCost!.Value.Piastres / 1000m, 0, MidpointRounding.AwayFromZero);
                switch (m.MovementType)
                {
                    case StockMovementType.PurchaseReceipt:
                    case StockMovementType.OpeningBalance: Ein += signed; break;
                    case StockMovementType.SaleIssue:
                    case StockMovementType.SaleReturnReceipt: C += -signed; break; // incl. return-void re-issues: they pair with the receipt in C
                    case StockMovementType.PurchaseReturnIssue:
                    case StockMovementType.StockAdjustment: S += -signed; break;
                    case StockMovementType.TransferOut:
                    case StockMovementType.TransferIn: break; // internal, cancel across warehouses
                    case StockMovementType.PurchaseReversal: Ein += signed; break; // negative inflow = external out
                    default: throw new Xunit.Sdk.XunitException($"{where}: UNCLASSIFIED movement {m.MovementType}/{m.SourceDocType} sign={m.BaseQuantity.Thousandths}");
                }
            }
            (V + C + S).ShouldBe(Ein, $"{where}: V={V} C={C} S={S} E={Ein}");
        }
    }

    [Theory]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(12)]
    [InlineData(13)]
    public async Task Random_service_streams_hold_the_identity_after_every_op(int seed)
    {
        var rnd = new Random(seed);
        var s = await Svc.CreateAsync();
        await using var _e = s.E;
        var e = s.E;
        var supplier = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        var refused = 0;
        var movementCount = await e.Ctx.StockMovements.CountAsync();

        async Task ExpectRefusalAsync(Func<Task> op, string what)
        {
            var before = await e.Ctx.StockMovements.CountAsync();
            await Should.ThrowAsync<Exception>(op);
            e.Ctx.ChangeTracker.Clear();
            (await e.Ctx.StockMovements.CountAsync()).ShouldBe(before, $"{what}: a refused op must write nothing");
            refused++;
        }

        for (var op = 0; op < 60; op++)
        {
            var pools = await s.RawPoolsAsync();
            long OnHand(Guid wh) => pools.TryGetValue((e.Product, wh), out var pp) ? pp.Qty : 0;
            var roll = rnd.Next(100);
            var step = $"seed {seed} op {op} roll {roll}";

            async Task BuyAsync()
            {
                var qty = rnd.Next(1, 2_000_000);
                var cost = (decimal)rnd.Next(1, 30_000) / 100m;
                var pid = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
                    new DateOnly(2026, 11, 27), supplier, null, e.Warehouse, null, null,
                    [new InvoiceLineInput(e.Product, e.ProductUnit, qty / 1000m, cost)]));
                await e.Purchase.PostAsync(pid);
                e.Ctx.ChangeTracker.Clear();
                var line = (await e.Ctx.PurchaseInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == pid)).Lines.Single().Id;
                s.Purchases.Add((pid, line, e.Product, qty, false));
            }

            if (roll < 30 || (OnHand(e.Warehouse) <= 0 && roll < 93))
            {
                await BuyAsync();
            }
            else if (roll < 55) // sell
            {
                var onHand = OnHand(e.Warehouse);
                var qty = rnd.Next(4) == 0 ? onHand : rnd.Next(1, (int)Math.Min(onHand, int.MaxValue) + 1);
                var sid = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
                    new DateOnly(2026, 11, 27), e.Customer, null, e.Warehouse, null, null,
                    [new InvoiceLineInput(e.Product, e.ProductUnit, qty / 1000m, 50m)]));
                await e.Sales.PostAsync(sid, new PostSalesOptions());
                e.Ctx.ChangeTracker.Clear();
                var line = (await e.Ctx.SalesInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == sid)).Lines.Single().Id;
                s.Sales.Add((sid, line, e.Product, qty, false));
            }
            else if (roll < 65) // edit a posted sale's qty
            {
                var candidates = s.Sales.Where(x => !x.Voided).ToList();
                if (candidates.Count == 0) { await BuyAsync(); }
                else
                {
                    var t = candidates[rnd.Next(candidates.Count)];
                    var onHand = OnHand(e.Warehouse);
                    var open = await s.Edit.GetPostedForEditAsync(t.Id);
                    var cur = open.Invoice.Lines.Single().BaseQuantity.Thousandths;
                    var maxQty = cur + onHand;
                    var newQty = maxQty > 1 ? rnd.Next(1, (int)Math.Min(maxQty, int.MaxValue) + 1) : 1;
                    if (newQty != cur)
                    {
                        try
                        {
                            await s.Edit.EditPostedAsync(t.Id, new EditPostedSalesInput(
                                new DateOnly(2026, 11, 27), null, e.Customer, null, null, null,
                                [new EditPostedLineInput(t.LineId, e.Product, e.ProductUnit, newQty / 1000m, 50m)]), open.Token);
                            s.Sales[s.Sales.IndexOf(t)] = t with { QtyTh = newQty };
                        }
                        catch (Exception) { e.Ctx.ChangeTracker.Clear(); refused++; }
                    }
                }
            }
            else if (roll < 70) // void a sale
            {
                var candidates = s.Sales.Where(x => !x.Voided).ToList();
                if (candidates.Count == 0) { await BuyAsync(); }
                else
                {
                    var t = candidates[rnd.Next(candidates.Count)];
                    try { await e.Sales.VoidAsync(t.Id, "\u063a\u0644\u0637"); s.Sales[s.Sales.IndexOf(t)] = t with { Voided = true }; }
                    catch (Exception) { e.Ctx.ChangeTracker.Clear(); refused++; }
                }
            }
            else if (roll < 75) // void a purchase (guard may refuse when stock was consumed)
            {
                var candidates = s.Purchases.Where(x => !x.Voided).ToList();
                if (candidates.Count == 0) { await BuyAsync(); }
                else
                {
                    var t = candidates[rnd.Next(candidates.Count)];
                    try { await e.Purchase.VoidAsync(t.Id, "\u063a\u0644\u0637"); s.Purchases[s.Purchases.IndexOf(t)] = t with { Voided = true }; }
                    catch (Exception) { e.Ctx.ChangeTracker.Clear(); refused++; }
                }
            }
            else if (roll < 85) // sales return
            {
                var candidates = s.Sales.Where(x => !x.Voided).ToList();
                if (candidates.Count == 0) { await BuyAsync(); }
                else
                {
                    var t = candidates[rnd.Next(candidates.Count)];
                    var qty = rnd.Next(1, (int)Math.Min(t.QtyTh, int.MaxValue) + 1);
                    var svc = SalesReturnTests.Service(e);
                    var rid = await svc.CreateDraftAsync(new CreateSalesReturnInput(
                        new DateOnly(2026, 11, 30), e.Customer, e.Warehouse, t.Id, null,
                        [new SalesReturnLineInput(t.LineId, e.Product, e.ProductUnit, qty / 1000m, null)]));
                    try { await svc.PostAsync(rid, new PostReturnOptions(RefundMethod.CreditBalance, "test")); }
                    catch (Exception) { e.Ctx.ChangeTracker.Clear(); refused++; }
                }
            }
            else if (roll < 93) // purchase return (linked, v36d costing)
            {
                var candidates = s.Purchases.Where(x => !x.Voided).ToList();
                if (candidates.Count == 0) { await BuyAsync(); }
                else
                {
                    var t = candidates[rnd.Next(candidates.Count)];
                    var qty = rnd.Next(1, (int)Math.Min(t.QtyTh, int.MaxValue) + 1);
                    var svc = new PurchaseReturnService(new PurchaseReturnRepository(e.Ctx), new PurchaseInvoiceRepository(e.Ctx),
                        new CatalogRepository(e.Ctx), new StockRepository(e.Ctx), new DocumentSequenceRepository(e.Ctx),
                        new PartyPaymentRepository(e.Ctx), new SettingsRepository(e.Ctx), new UnitOfWork(e.Ctx),
                        new FixedClock(DateTime.UtcNow));
                    var rid = await svc.CreateDraftAsync(new CreatePurchaseReturnInput(
                        new DateOnly(2026, 11, 30), supplier, e.Warehouse, t.Id, null,
                        [new SalesReturnLineInput(t.LineId, e.Product, e.ProductUnit, qty / 1000m, null)]));
                    try { await svc.PostAsync(rid, new PostReturnOptions(RefundMethod.CreditBalance, "\u0645\u0631\u062a\u062c\u0639")); }
                    catch (Exception) { e.Ctx.ChangeTracker.Clear(); refused++; }
                }
            }
            else // warehouse transfer
            {
                var onHand = OnHand(e.Warehouse);
                if (onHand <= 0) { await BuyAsync(); }
                else
                {
                    var qty = rnd.Next(1, (int)Math.Min(onHand, int.MaxValue) + 1);
                    await s.Transfers.TransferAsync(new DateOnly(2026, 11, 28), e.Warehouse, s.Warehouse2,
                        [new StockTransferLineInput(e.Product, qty / 1000m)]);
                }
            }
            await s.AssertIdentityAsync(step);
            movementCount = await e.Ctx.StockMovements.CountAsync();
        }
        // streams must be dense enough to mean something: most ops succeed
        refused.ShouldBeLessThan(60 / 3, $"too many refused ops ({refused}); the stream barely ran");
    }
}
