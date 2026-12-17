using Microsoft.EntityFrameworkCore;
using Alabed.Application;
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
/// TESTER minimal repros for the void-side conservation hole (PO-59). The shared shape: a reversal
/// valued at the ORIGINAL document cost with a QUANTITY-only guard can remove more value than the
/// pool holds after the average moved; the Replay Math.Max(value,0) clamp then hides a negative raw
/// value and V + C + S == E breaks. Red until PO-59 lands, green after.
/// T3 is characterization, not a refusal: the linked purchase-return clamp keeps internal
/// conservation but opens a document-credit vs ledger-deduction gap, pinned with numbers.
/// </summary>
public class VoidConservationReproTests
{
    private static readonly DateOnly D = new(2026, 11, 27);

    private static async Task<(SalesPostingTests.Env E, Guid Supplier)> BootAsync()
    {
        var e = await SalesPostingTests.Env.CreateAsync(true);
        var sup = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        return (e, sup);
    }

    private static async Task<(Guid Id, Guid Line)> BuyAsync(SalesPostingTests.Env e, Guid sup, decimal qty, decimal cost)
    {
        var pid = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            D, sup, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, qty, cost)]));
        await e.Purchase.PostAsync(pid);
        e.Ctx.ChangeTracker.Clear();
        var line = (await e.Ctx.PurchaseInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == pid)).Lines.Single().Id;
        return (pid, line);
    }

    private static async Task<(long Qty, long RawValue)> RawPoolAsync(SalesPostingTests.Env e)
    {
        e.Ctx.ChangeTracker.Clear();
        var ms = await e.Ctx.StockMovements.Where(m => m.ProductId == e.Product && m.WarehouseId == e.Warehouse)
            .OrderBy(m => m.Date).ThenBy(m => m.CreatedAt).ToListAsync();
        long qty = 0, value = 0;
        foreach (var m in ms)
        {
            long signed = m.CostAmount?.Piastres ?? (m.UnitCost is { } u
                ? (long)Math.Round(m.BaseQuantity.Thousandths * (decimal)u.Piastres / 1000m, 0, MidpointRounding.AwayFromZero)
                : 0);
            value += signed;
            qty += m.BaseQuantity.Thousandths;
        }
        return (qty, value);
    }

    [Fact]
    public async Task PO59_purchase_void_that_would_take_pool_value_negative_is_refused()
    {
        var (e, sup) = await BootAsync(); await using var _e = e;
        var (p1, _) = await BuyAsync(e, sup, 10m, 30m);          // 30000
        await BuyAsync(e, sup, 10m, 10m);                        // pool 20 / 40000
        var sale = await e.Draft(10m, 99m);
        await e.Sales.PostAsync(sale, new PostSalesOptions());   // stamped -20000; pool 10 / 20000
        // Voiding the 30.00 purchase would reverse -30000 against a 20000 pool (qty guard passes 10>=10).
        var ex = await Should.ThrowAsync<DomainException>(() => e.Purchase.VoidAsync(p1, "غلط"));
        // PO-62 final wording: reason plus the right road.
        ex.Message.ShouldBe("الفاتورة دي مينفعش تتلغي لأن جزء من بضاعتها اتصرف وقيمته دخل في التكلفة. لو البضاعة راجعة للمورد اعمل مرتجع مشتريات، ولو الفاتورة نفسها متسجلة غلط اعمل مرتجع للفاتورة الغلط وسجّل الصح من الأول.");
        var (qty, raw) = await RawPoolAsync(e);
        qty.ShouldBe(10000);
        raw.ShouldBe(20000, "the refused void must leave the pool untouched");
    }

    [Fact]
    public async Task PO59_sale_return_void_that_would_take_pool_value_negative_is_refused()
    {
        var (e, sup) = await BootAsync(); await using var _e = e;
        await BuyAsync(e, sup, 10m, 30m);                        // pool 10 / 30000
        var sale = await e.Draft(10m, 99m);
        await e.Sales.PostAsync(sale, new PostSalesOptions());   // pool 0; COGS 30000
        e.Ctx.ChangeTracker.Clear();
        var lineId = (await e.Ctx.SalesInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == sale)).Lines.Single().Id;
        var rsvc = SalesReturnTests.Service(e);
        var rid = await rsvc.CreateDraftAsync(new CreateSalesReturnInput(D, e.Customer, e.Warehouse, sale, null,
            [new SalesReturnLineInput(lineId, e.Product, e.ProductUnit, 5m, null)]));
        await rsvc.PostAsync(rid, new PostReturnOptions(RefundMethod.CreditBalance, "عيب")); // +15000, pool 5 / 15000
        await BuyAsync(e, sup, 10m, 10m);                        // pool 15 / 25000
        var sale2 = await e.Draft(8m, 99m);
        await e.Sales.PostAsync(sale2, new PostSalesOptions());  // stamped -13333; pool 7 / 11667
        // Voiding the return re-issues 5 at the ORIGINAL 15000 stamp against a 11667 pool (qty guard passes 5<=7).
        var ex = await Should.ThrowAsync<DomainException>(() => rsvc.VoidAsync(rid, "غلط"));
        // PO-confirmed amended wording (8:43): reason plus the right road.
        ex.Message.ShouldBe("المرتجع ده مينفعش يتلغي لأن جزء من بضاعته اتصرف وقيمته دخل في التكلفة. لو التسجيل كان غلط، صحح بمستند جديد حسب اللي حصل فعلا (مش بإلغاء المرتجع).");
        var (qty, raw) = await RawPoolAsync(e);
        qty.ShouldBe(7000);
        raw.ShouldBe(11667, "the refused void must leave the pool untouched");
    }

    [Fact]
    public async Task Linked_purchase_return_clamp_conserves_internally_but_opens_a_document_credit_gap()
    {
        // CHARACTERIZATION (supervisor/PO reconcile the gap externally): a linked return stamps
        // round(qty x receipt cost) CLAMPED to the pool. When the receipt is dearer than the moved
        // average, the ledger deducts less than the receipt cost: internal identity still holds
        // exactly, but the deduction (20000) is below the receipt-basis credit (30000).
        var (e, sup) = await BootAsync(); await using var _e = e;
        var (p1, line1) = await BuyAsync(e, sup, 10m, 30m);
        await BuyAsync(e, sup, 10m, 10m);                        // pool 20 / 40000
        var sale = await e.Draft(10m, 99m);
        await e.Sales.PostAsync(sale, new PostSalesOptions());   // pool 10 / 20000
        var svc = new PurchaseReturnService(new PurchaseReturnRepository(e.Ctx), new PurchaseInvoiceRepository(e.Ctx),
            new CatalogRepository(e.Ctx), new StockRepository(e.Ctx), new DocumentSequenceRepository(e.Ctx),
            new PartyPaymentRepository(e.Ctx), new SettingsRepository(e.Ctx), new UnitOfWork(e.Ctx),
            new FixedClock(DateTime.UtcNow));
        var rid = await svc.CreateDraftAsync(new CreatePurchaseReturnInput(D, sup, e.Warehouse, p1, null,
            [new SalesReturnLineInput(line1, e.Product, e.ProductUnit, 10m, null)]));
        await svc.PostAsync(rid, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع"));
        e.Ctx.ChangeTracker.Clear();
        var issue = await e.Ctx.StockMovements.SingleAsync(m => m.MovementType == StockMovementType.PurchaseReturnIssue);
        issue.CostAmount!.Value.Piastres.ShouldBe(-20000,
            "clamped to the pool: the receipt-basis 30000 exceeds the 20000 the pool holds");
        var (qty, raw) = await RawPoolAsync(e);
        qty.ShouldBe(0);
        raw.ShouldBe(0, "pool closes exactly; internal conservation holds");
        var ret = await e.Ctx.PurchaseReturns.SingleAsync(r => r.Id == rid);
        // PO-60: the variance is stored on the document and shown as a plain Arabic line.
        ret.ValuationVariance.Piastres.ShouldBe(10000, "supplier credit 30000 - stock removed 20000");
        var note = await svc.GetValuationVarianceNoteAsync(rid);
        note.ShouldBe("فرق تقييم: المورد هيخصم 300.00 والمخزون نزل 200.00، الفرق 100.00 لصالحك");
    }

    [Fact]
    public async Task PO60_multi_line_same_product_return_second_line_clamp_sees_the_first_lines_deduction()
    {
        // MANDATORY (PO, 8:43): two lines of the SAME product in one return, combined attributed
        // value above the pool. Purchase A carries two 5-unit lines @ 30.00; after a cheap receipt
        // and a sale the pool is 10 / 20000. Line 1 stamps -15000 (pool 5 / 5000); line 2 MUST clamp
        // against the REMAINING pool: -5000, never -15000. Stamps never exceed the pool; the stored
        // variance (10000) matches the note.
        var (e, sup) = await BootAsync(); await using var _e = e;
        var pa = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            D, sup, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 5m, 30m),
             new InvoiceLineInput(e.Product, e.ProductUnit, 5m, 30m)]));
        await e.Purchase.PostAsync(pa);                                     // pool 10 / 30000
        var (pb, _) = await BuyAsync(e, sup, 10m, 10m);                     // pool 20 / 40000
        var sale = await e.Draft(10m, 99m);
        await e.Sales.PostAsync(sale, new PostSalesOptions());              // pool 10 / 20000
        e.Ctx.ChangeTracker.Clear();
        var lines = (await e.Ctx.PurchaseInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == pa)).Lines
            .OrderBy(l => l.LineNo).ToList();
        var svc = new PurchaseReturnService(new PurchaseReturnRepository(e.Ctx), new PurchaseInvoiceRepository(e.Ctx),
            new CatalogRepository(e.Ctx), new StockRepository(e.Ctx), new DocumentSequenceRepository(e.Ctx),
            new PartyPaymentRepository(e.Ctx), new SettingsRepository(e.Ctx), new UnitOfWork(e.Ctx),
            new FixedClock(DateTime.UtcNow));
        var rid = await svc.CreateDraftAsync(new CreatePurchaseReturnInput(D, sup, e.Warehouse, pa, null,
            [new SalesReturnLineInput(lines[0].Id, e.Product, e.ProductUnit, 5m, null),
             new SalesReturnLineInput(lines[1].Id, e.Product, e.ProductUnit, 5m, null)]));
        await svc.PostAsync(rid, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع"));
        e.Ctx.ChangeTracker.Clear();
        var stamps = (await e.Ctx.StockMovements.Where(m => m.MovementType == StockMovementType.PurchaseReturnIssue)
                .ToListAsync()).Select(m => m.CostAmount!.Value.Piastres).OrderBy(x => x).ToList();
        stamps.ShouldBe([-15000, -5000], "the second line clamps against the pool AFTER the first line's deduction");
        var (qty, raw) = await RawPoolAsync(e);
        qty.ShouldBe(0);
        raw.ShouldBe(0, "stamps never exceed the pool: no negative raw value, clamp never needed");
        var ret = await e.Ctx.PurchaseReturns.SingleAsync(r => r.Id == rid);
        ret.ValuationVariance.Piastres.ShouldBe(10000, "credit 30000 - stock removed 20000");
        var note = await svc.GetValuationVarianceNoteAsync(rid);
        note.ShouldBe("فرق تقييم: المورد هيخصم 300.00 والمخزون نزل 200.00، الفرق 100.00 لصالحك");
    }

    [Fact]
    public async Task Voiding_a_clamped_linked_purchase_return_restores_the_stamped_value_not_the_receipt_cost()
    {
        // Supervisor finding (round 3 review): the void re-adds a PurchaseReceipt valued at the
        // return issue's UnitCost (the receipt cost 3000/unit) instead of the CLAMPED stamp (20000),
        // inflating the pool by exactly the variance. Expected: restore what was removed, 20000.
        // Red before the round-4 fix (pool reads 10/30000), green after (10/20000).
        var (e, sup) = await BootAsync(); await using var _e = e;
        var (p1, line1) = await BuyAsync(e, sup, 10m, 30m);
        await BuyAsync(e, sup, 10m, 10m);                        // pool 20 / 40000
        var sale = await e.Draft(10m, 99m);
        await e.Sales.PostAsync(sale, new PostSalesOptions());   // pool 10 / 20000
        var svc = new PurchaseReturnService(new PurchaseReturnRepository(e.Ctx), new PurchaseInvoiceRepository(e.Ctx),
            new CatalogRepository(e.Ctx), new StockRepository(e.Ctx), new DocumentSequenceRepository(e.Ctx),
            new PartyPaymentRepository(e.Ctx), new SettingsRepository(e.Ctx), new UnitOfWork(e.Ctx),
            new FixedClock(DateTime.UtcNow));
        var rid = await svc.CreateDraftAsync(new CreatePurchaseReturnInput(D, sup, e.Warehouse, p1, null,
            [new SalesReturnLineInput(line1, e.Product, e.ProductUnit, 10m, null)]));
        await svc.PostAsync(rid, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع")); // stamp -20000, pool 0/0, variance 10000
        await svc.VoidAsync(rid, "غلط");
        var (qty, raw) = await RawPoolAsync(e);
        qty.ShouldBe(10000, "the 10 units come back");
        raw.ShouldBe(20000, "the void restores the clamped stamp (what the pool actually gave up), not the 30000 receipt cost");
        e.Ctx.ChangeTracker.Clear();
        var ret = await e.Ctx.PurchaseReturns.SingleAsync(r => r.Id == rid);
        ret.ValuationVariance.Piastres.ShouldBe(10000, "the voided document keeps its recorded variance");
        ret.Status.ShouldBe(DocumentStatus.Voided);
    }

    [Fact]
    public async Task PO63_unlinked_manual_price_above_pool_share_stores_and_shows_the_variance()
    {
        // PO-63: unlinked returns carry variance too: return total (manual credited price) minus
        // the pool-share stamp. Manual 25.00 x 10 = 25000 credit vs pool 10/20000 -> +5000 لصالحك.
        var (e, sup) = await BootAsync(); await using var _e = e;
        await BuyAsync(e, sup, 10m, 30m);
        await BuyAsync(e, sup, 10m, 10m);
        var sale = await e.Draft(10m, 99m);
        await e.Sales.PostAsync(sale, new PostSalesOptions());   // pool 10 / 20000
        var svc = new PurchaseReturnService(new PurchaseReturnRepository(e.Ctx), new PurchaseInvoiceRepository(e.Ctx),
            new CatalogRepository(e.Ctx), new StockRepository(e.Ctx), new DocumentSequenceRepository(e.Ctx),
            new PartyPaymentRepository(e.Ctx), new SettingsRepository(e.Ctx), new UnitOfWork(e.Ctx),
            new FixedClock(DateTime.UtcNow));
        var rid = await svc.CreateDraftAsync(new CreatePurchaseReturnInput(D, sup, e.Warehouse, null, null,
            [new SalesReturnLineInput(null, e.Product, e.ProductUnit, 10m, 25m)])); // unlinked, manual price
        await svc.PostAsync(rid, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع"));
        e.Ctx.ChangeTracker.Clear();
        var issue = await e.Ctx.StockMovements.SingleAsync(m => m.MovementType == StockMovementType.PurchaseReturnIssue);
        issue.CostAmount!.Value.Piastres.ShouldBe(-20000, "unlinked stamps the pool share (full draw = remainder)");
        var (qty, raw) = await RawPoolAsync(e);
        qty.ShouldBe(0);
        raw.ShouldBe(0);
        var ret = await e.Ctx.PurchaseReturns.SingleAsync(r => r.Id == rid);
        ret.ValuationVariance.Piastres.ShouldBe(5000, "PO-63: return total 25000 - stamps 20000");
        var note = await svc.GetValuationVarianceNoteAsync(rid);
        note.ShouldBe("فرق تقييم: المورد هيخصم 250.00 والمخزون نزل 200.00، الفرق 50.00 لصالحك");
    }

    [Fact]
    public async Task PO63_unlinked_manual_price_below_pool_share_shows_the_ضدك_branch()
    {
        // PO-63 sign branch: manual 15.00 x 10 = 15000 credit vs pool 10/20000 -> -5000 ضدك.
        var (e, sup) = await BootAsync(); await using var _e = e;
        await BuyAsync(e, sup, 10m, 30m);
        await BuyAsync(e, sup, 10m, 10m);
        var sale = await e.Draft(10m, 99m);
        await e.Sales.PostAsync(sale, new PostSalesOptions());   // pool 10 / 20000
        var svc = new PurchaseReturnService(new PurchaseReturnRepository(e.Ctx), new PurchaseInvoiceRepository(e.Ctx),
            new CatalogRepository(e.Ctx), new StockRepository(e.Ctx), new DocumentSequenceRepository(e.Ctx),
            new PartyPaymentRepository(e.Ctx), new SettingsRepository(e.Ctx), new UnitOfWork(e.Ctx),
            new FixedClock(DateTime.UtcNow));
        var rid = await svc.CreateDraftAsync(new CreatePurchaseReturnInput(D, sup, e.Warehouse, null, null,
            [new SalesReturnLineInput(null, e.Product, e.ProductUnit, 10m, 15m)]));
        await svc.PostAsync(rid, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع"));
        e.Ctx.ChangeTracker.Clear();
        var ret = await e.Ctx.PurchaseReturns.SingleAsync(r => r.Id == rid);
        ret.ValuationVariance.Piastres.ShouldBe(-5000, "return total 15000 - stamps 20000");
        var note = await svc.GetValuationVarianceNoteAsync(rid);
        note.ShouldBe("فرق تقييم: المورد هيخصم 150.00 والمخزون نزل 200.00، الفرق 50.00 ضدك");
        var (qty, raw) = await RawPoolAsync(e);
        qty.ShouldBe(0);
        raw.ShouldBe(0);
    }

    [Fact]
    public async Task Replay_clamp_is_defensive_only_and_never_engages_on_normal_posted_flows()
    {
        // Loud tripwire for the PO-59 contract: buy/sell/edit/return/void flows must never NEED the
        // Math.Max(value, 0) clamp. If a future change reintroduces a negative raw value, this fails.
        var (e, sup) = await BootAsync(); await using var _e = e;
        await BuyAsync(e, sup, 7m, 33.33m);
        var sale = await e.Draft(3m, 99m);
        await e.Sales.PostAsync(sale, new PostSalesOptions());
        var (qty, raw) = await RawPoolAsync(e);
        raw.ShouldBeGreaterThanOrEqualTo(0, $"clamp engaged: qty={qty} raw={raw}");
        e.Ctx.ChangeTracker.Clear();
        var replayed = StockLedger.Replay(await new StockRepository(e.Ctx).GetMovementsAsync(e.Product, e.Warehouse));
        replayed.StockValue.Piastres.ShouldBe(raw, "Replay must equal the raw sum when the clamp never engages");
    }
}
