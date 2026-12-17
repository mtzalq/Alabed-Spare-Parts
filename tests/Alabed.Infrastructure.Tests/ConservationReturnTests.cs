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

/// <summary>PO-58 return-at-exhaustion both ways, near-zero legacy/stamped mix, and legacy unkeyed ambiguity.</summary>
public class ConservationReturnTests
{
    private static readonly DateOnly D = new(2026, 11, 27);

    private static PurchaseReturnService PurchaseSvc(SalesPostingTests.Env e) => new(
        new PurchaseReturnRepository(e.Ctx), new PurchaseInvoiceRepository(e.Ctx), new CatalogRepository(e.Ctx),
        new StockRepository(e.Ctx), new DocumentSequenceRepository(e.Ctx), new PartyPaymentRepository(e.Ctx),
        new SettingsRepository(e.Ctx), new UnitOfWork(e.Ctx), new FixedClock(DateTime.UtcNow));

    private static async Task<(Guid Purchase, Guid Line, Guid Supplier)> BuyAsync(SalesPostingTests.Env e, decimal qty, decimal cost)
    {
        var sup = await e.Catalog.CreatePartyAsync("S" + Guid.NewGuid().ToString("N")[..4], "مورد", PartyType.Supplier);
        var pid = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(D, sup, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, qty, cost)]));
        await e.Purchase.PostAsync(pid);
        e.Ctx.ChangeTracker.Clear();
        var line = (await e.Ctx.PurchaseInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == pid)).Lines.Single().Id;
        return (pid, line, sup);
    }

    private static async Task<StockLedger.StockPosition> PositionAsync(SalesPostingTests.Env e)
    {
        e.Ctx.ChangeTracker.Clear();
        return StockLedger.Replay(await new StockRepository(e.Ctx).GetMovementsAsync(e.Product, e.Warehouse));
    }

    [Fact]
    public async Task Buy_return_all_closes_the_pool_at_exactly_zero()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var (pid, line, sup) = await BuyAsync(e, 7m, 33.33m);   // 7 x 3333 = 23331
        var svc = PurchaseSvc(e);
        var rid = await svc.CreateDraftAsync(new CreatePurchaseReturnInput(new DateOnly(2026, 11, 30), sup, e.Warehouse, pid, null,
            [new SalesReturnLineInput(line, e.Product, e.ProductUnit, 7m, null)]));
        await svc.PostAsync(rid, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع"));
        e.Ctx.ChangeTracker.Clear();
        var issue = await e.Ctx.StockMovements.SingleAsync(m => m.MovementType == StockMovementType.PurchaseReturnIssue);
        issue.CostAmount!.Value.Piastres.ShouldBe(-23331);
        var pos = await PositionAsync(e);
        pos.QuantityOnHand.Thousandths.ShouldBe(0);
        pos.StockValue.Piastres.ShouldBe(0);
    }

    [Fact]
    public async Task Partial_linked_purchase_return_uses_the_receipt_cost_and_the_rest_closes_at_zero()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var (pid, line, sup) = await BuyAsync(e, 7m, 33.33m);
        var svc = PurchaseSvc(e);
        foreach (var q in new[] { 3m, 4m })
        {
            var rid = await svc.CreateDraftAsync(new CreatePurchaseReturnInput(new DateOnly(2026, 11, 30), sup, e.Warehouse, pid, null,
                [new SalesReturnLineInput(line, e.Product, e.ProductUnit, q, null)]));
            await svc.PostAsync(rid, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع"));
            e.Ctx.ChangeTracker.Clear();
        }
        var amounts = (await e.Ctx.StockMovements.Where(m => m.MovementType == StockMovementType.PurchaseReturnIssue).ToListAsync())
            .Select(m => m.CostAmount!.Value.Piastres).OrderBy(x => x).ToList();
        amounts.ShouldBe([-13332, -9999]);                       // 4 x 3333 closes the pool exactly, 3 x 3333 first
        amounts.Sum().ShouldBe(-23331);
        (await PositionAsync(e)).StockValue.Piastres.ShouldBe(0);
    }

    [Fact]
    public async Task Sell_all_return_and_resell_keeps_ledger_and_COGS_exact()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        await BuyAsync(e, 7m, 33.33m);                           // pool 23331
        var s1 = await e.Draft(7m, 50m);
        await e.Sales.PostAsync(s1, new PostSalesOptions());
        e.Ctx.ChangeTracker.Clear();
        var lineId = (await e.Ctx.SalesInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == s1)).Lines.Single().Id;
        var rsvc = SalesReturnTests.Service(e);
        var rid = await rsvc.CreateDraftAsync(new CreateSalesReturnInput(new DateOnly(2026, 11, 30), e.Customer, e.Warehouse, s1, null,
            [new SalesReturnLineInput(lineId, e.Product, e.ProductUnit, 7m, null)]));
        await rsvc.PostAsync(rid, new PostReturnOptions(RefundMethod.CreditBalance, "test"));
        e.Ctx.ChangeTracker.Clear();
        (await PositionAsync(e)).StockValue.Piastres.ShouldBe(23331);   // pool restored whole
        var s2 = await e.Draft(7m, 50m);
        await e.Sales.PostAsync(s2, new PostSalesOptions());
        e.Ctx.ChangeTracker.Clear();
        var issues = (await e.Ctx.StockMovements.Where(m => m.MovementType == StockMovementType.SaleIssue).ToListAsync())
            .Select(m => m.CostAmount!.Value.Piastres).ToList();
        issues.ShouldBe([-23331, -23331]);
        (await PositionAsync(e)).StockValue.Piastres.ShouldBe(0);
    }

    [Fact]
    public async Task Near_zero_mix_of_legacy_unstamped_and_stamped_outflows_never_goes_negative()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var (pid, line, sup) = await BuyAsync(e, 3m, 10m);       // 3000
        var s1 = await e.Draft(1m, 20m);
        await e.Sales.PostAsync(s1, new PostSalesOptions());     // stamped -1000
        e.Ctx.ChangeTracker.Clear();
        // make the first issue a legacy row (no stamp): replay uses the old average path (-1000 as well)
        await e.Ctx.Database.ExecuteSqlRawAsync("UPDATE StockMovements SET CostAmount = NULL WHERE MovementType = {0}", (int)StockMovementType.SaleIssue);
        e.Ctx.ChangeTracker.Clear();
        var s2 = await e.Draft(1m, 20m);
        await e.Sales.PostAsync(s2, new PostSalesOptions());     // stamped from the pool after the legacy row
        e.Ctx.ChangeTracker.Clear();
        var svc = PurchaseSvc(e);
        var rid = await svc.CreateDraftAsync(new CreatePurchaseReturnInput(new DateOnly(2026, 11, 30), sup, e.Warehouse, pid, null,
            [new SalesReturnLineInput(line, e.Product, e.ProductUnit, 1m, null)]));
        await svc.PostAsync(rid, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع"));
        var pos = await PositionAsync(e);
        pos.QuantityOnHand.Thousandths.ShouldBe(0);
        pos.StockValue.Piastres.ShouldBe(0);                     // 3000 - 1000(legacy) - 1000 - 1000 exactly
    }

    [Fact]
    public async Task Legacy_unkeyed_ambiguous_sales_lines_still_refuse()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true); await TestStock.SeedAsync(e.Ctx, e.Product);
        var sale = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(D, e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 2m, 20m), new InvoiceLineInput(e.Product, e.ProductUnit, 2m, 30m)]));
        await e.Sales.PostAsync(sale, new PostSalesOptions());
        var issues = await e.Ctx.StockMovements.Where(m => m.SourceDocId == sale).ToListAsync();
        await e.Ctx.Database.ExecuteSqlInterpolatedAsync($"UPDATE StockMovements SET UnitCost=500, SourceLineId=NULL, CostAmount=NULL WHERE Id={issues[0].Id}");
        await e.Ctx.Database.ExecuteSqlInterpolatedAsync($"UPDATE StockMovements SET UnitCost=900, SourceLineId=NULL, CostAmount=NULL WHERE Id={issues[1].Id}");
        e.Ctx.ChangeTracker.Clear();
        var line = (await e.Ctx.SalesInvoices.Include(i => i.Lines).SingleAsync()).Lines.First().Id;
        var svc = SalesReturnTests.Service(e);
        var rid = await svc.CreateDraftAsync(new CreateSalesReturnInput(new DateOnly(2026, 11, 30), e.Customer, e.Warehouse, sale, null,
            [new SalesReturnLineInput(line, e.Product, e.ProductUnit, 1m, null)]));
        var count = await e.Ctx.StockMovements.CountAsync();
        var ex = await Should.ThrowAsync<DomainException>(() => svc.PostAsync(rid, new PostReturnOptions(RefundMethod.CreditBalance, "test")));
        ex.Message.ShouldContain("مش محددة بأمان");
        e.Ctx.ChangeTracker.Clear();
        (await e.Ctx.SalesReturns.SingleAsync()).Number.ShouldBeNull();
        (await e.Ctx.StockMovements.CountAsync()).ShouldBe(count);
    }

    [Fact]
    public async Task Sale_from_an_unknown_cost_pool_keeps_a_null_stamp_and_the_unknown_flag()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var stock = new StockRepository(e.Ctx);
        await stock.AddMovementAsync(new StockMovement(e.Product, e.Warehouse, null, Quantity.FromUnits(5), null,
            StockMovementType.OpeningBalance, DocumentKind.OpeningBalance, Guid.NewGuid(), DateTime.UtcNow, DateTime.UtcNow));
        await BuyAsync(e, 5m, 10m);
        var sale = await e.Draft(2m, 99m);
        await e.Sales.PostAsync(sale, new PostSalesOptions());
        e.Ctx.ChangeTracker.Clear();
        var issue = await e.Ctx.StockMovements.SingleAsync(m => m.MovementType == StockMovementType.SaleIssue);
        issue.CostAmount.ShouldBeNull();
        issue.CostUnknown.ShouldBeTrue();
    }
}

public class PurchaseVoidValueGuardTests
{
    private static readonly DateOnly D = new(2026, 11, 27);

    private static async Task<Guid> BuyAsync(SalesPostingTests.Env e, decimal qty, decimal cost)
    {
        var sup = await e.Catalog.CreatePartyAsync("S" + Guid.NewGuid().ToString("N")[..4], "مورد", PartyType.Supplier);
        var pid = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(D, sup, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, qty, cost)]));
        await e.Purchase.PostAsync(pid);
        return pid;
    }

    private static async Task<StockLedger.StockPosition> PositionAsync(SalesPostingTests.Env e)
    {
        e.Ctx.ChangeTracker.Clear();
        return StockLedger.Replay(await new StockRepository(e.Ctx).GetMovementsAsync(e.Product, e.Warehouse));
    }

    [Fact]
    public async Task Void_that_would_drive_pool_value_negative_is_refused_and_changes_nothing()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var dear = await BuyAsync(e, 10m, 30m);   // 30000
        await BuyAsync(e, 10m, 10m);              // 10000 -> pool 20 / 40000
        var sale = await e.Draft(10m, 99m);
        await e.Sales.PostAsync(sale, new PostSalesOptions());   // stamped -20000, pool 10 / 20000
        e.Ctx.ChangeTracker.Clear();
        var before = await e.Ctx.StockMovements.CountAsync();
        var ex = await Should.ThrowAsync<DomainException>(() => e.Purchase.VoidAsync(dear, "خطأ"));
        ex.Message.ShouldContain("مينفعش تتلغي");
        e.Ctx.ChangeTracker.Clear();
        (await e.Ctx.StockMovements.CountAsync()).ShouldBe(before);
        var pos = await PositionAsync(e);
        pos.RawValue.ShouldBe(20000);
        pos.StockValue.Piastres.ShouldBe(20000);
    }

    [Fact]
    public async Task Void_that_unwinds_exactly_keeps_working_and_raw_value_never_goes_negative()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        await BuyAsync(e, 10m, 10m);
        var second = await BuyAsync(e, 10m, 30m);
        e.Ctx.ChangeTracker.Clear();
        await e.Purchase.VoidAsync(second, "خطأ");
        var pos = await PositionAsync(e);
        pos.QuantityOnHand.Thousandths.ShouldBe(10000);
        pos.RawValue.ShouldBe(10000);
    }

    [Fact]
    public async Task Sales_return_void_that_would_drive_pool_value_negative_is_refused()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        await BuyAsync(e, 10m, 10m);                       // 10000
        var s1 = await e.Draft(10m, 50m);
        await e.Sales.PostAsync(s1, new PostSalesOptions());   // pool 0
        e.Ctx.ChangeTracker.Clear();
        var lineId = (await e.Ctx.SalesInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == s1)).Lines.Single().Id;
        var rsvc = SalesReturnTests.Service(e);
        var rid = await rsvc.CreateDraftAsync(new CreateSalesReturnInput(new DateOnly(2026, 11, 30), e.Customer, e.Warehouse, s1, null,
            [new SalesReturnLineInput(lineId, e.Product, e.ProductUnit, 10m, null)]));
        await rsvc.PostAsync(rid, new PostReturnOptions(RefundMethod.CreditBalance, "test"));   // pool 10 / 10000
        var s2 = await e.Draft(4m, 50m);
        await e.Sales.PostAsync(s2, new PostSalesOptions());    // pool 6 / 6000
        var pos = await PositionAsync(e);
        pos.RawValue.ShouldBe(6000);
        // voiding the return (10 units / 10000) must be refused on quantity (6 < 10), never absorbed.
        await Should.ThrowAsync<DomainException>(() => rsvc.VoidAsync(rid, "خطأ"));
        (await PositionAsync(e)).RawValue.ShouldBe(6000);
    }

    [Fact]
    public async Task Sales_return_void_value_only_hole_is_refused()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        await BuyAsync(e, 10m, 10m);                           // 10000
        var s1 = await e.Draft(10m, 50m);
        await e.Sales.PostAsync(s1, new PostSalesOptions());   // pool 0
        e.Ctx.ChangeTracker.Clear();
        var lineId = (await e.Ctx.SalesInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == s1)).Lines.Single().Id;
        var rsvc = SalesReturnTests.Service(e);
        var rid = await rsvc.CreateDraftAsync(new CreateSalesReturnInput(new DateOnly(2026, 11, 30), e.Customer, e.Warehouse, s1, null,
            [new SalesReturnLineInput(lineId, e.Product, e.ProductUnit, 10m, null)]));
        await rsvc.PostAsync(rid, new PostReturnOptions(RefundMethod.CreditBalance, "test"));   // 10 / 10000
        await BuyAsync(e, 10m, 1m);                            // 20 / 11000
        var s2 = await e.Draft(10m, 50m);
        await e.Sales.PostAsync(s2, new PostSalesOptions());   // stamped -5500 -> 10 / 5500
        (await PositionAsync(e)).RawValue.ShouldBe(5500);
        // quantity suffices (10 >= 10) but reversing 10000 would leave -4500: must refuse.
        await Should.ThrowAsync<DomainException>(() => rsvc.VoidAsync(rid, "خطأ"));
        (await PositionAsync(e)).RawValue.ShouldBe(5500);
    }
}

public class LinkedReturnClampVarianceTests
{
    [Fact]
    public async Task Linked_return_against_the_dear_receipt_posts_stamps_the_pool_and_stores_the_variance()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var sup = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        async Task<(Guid, Guid)> Buy(decimal q, decimal c)
        {
            var id = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(new DateOnly(2026, 11, 27), sup, null, e.Warehouse, null, null,
                [new InvoiceLineInput(e.Product, e.ProductUnit, q, c)]));
            await e.Purchase.PostAsync(id);
            e.Ctx.ChangeTracker.Clear();
            return (id, (await e.Ctx.PurchaseInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == id)).Lines.Single().Id);
        }
        var (dear, dearLine) = await Buy(10m, 30m);   // 30000
        await Buy(10m, 10m);                           // pool 20 / 40000
        var sale = await e.Draft(10m, 99m);
        await e.Sales.PostAsync(sale, new PostSalesOptions());   // stamped -20000, pool 10 / 20000
        e.Ctx.ChangeTracker.Clear();
        var svc = new PurchaseReturnService(
            new PurchaseReturnRepository(e.Ctx), new PurchaseInvoiceRepository(e.Ctx), new CatalogRepository(e.Ctx),
            new StockRepository(e.Ctx), new DocumentSequenceRepository(e.Ctx), new PartyPaymentRepository(e.Ctx),
            new SettingsRepository(e.Ctx), new UnitOfWork(e.Ctx), new FixedClock(DateTime.UtcNow));
        var rid = await svc.CreateDraftAsync(new CreatePurchaseReturnInput(new DateOnly(2026, 11, 30), sup, e.Warehouse, dear, null,
            [new SalesReturnLineInput(dearLine, e.Product, e.ProductUnit, 10m, null)]));
        await svc.PostAsync(rid, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع"));
        e.Ctx.ChangeTracker.Clear();
        var issue = await e.Ctx.StockMovements.SingleAsync(m => m.MovementType == StockMovementType.PurchaseReturnIssue);
        issue.CostAmount!.Value.Piastres.ShouldBe(-20000);
        var pos = StockLedger.Replay(await new StockRepository(e.Ctx).GetMovementsAsync(e.Product, e.Warehouse));
        pos.QuantityOnHand.Thousandths.ShouldBe(0);
        pos.RawValue.ShouldBe(0);
        var ret = await e.Ctx.PurchaseReturns.SingleAsync();
        ret.Total.Piastres.ShouldBe(30000);
        ret.ValuationVariance.Piastres.ShouldBe(10000);
        var note = await svc.GetValuationVarianceNoteAsync(rid);
        note.ShouldBe("فرق تقييم: المورد هيخصم 300.00 والمخزون نزل 200.00، الفرق 100.00 لصالحك");
        // PO-61: voiding the clamped return restores exactly the stamp it deducted.
        await svc.VoidAsync(rid, "اختبار");
        e.Ctx.ChangeTracker.Clear();
        var afterVoid = StockLedger.Replay(await new StockRepository(e.Ctx).GetMovementsAsync(e.Product, e.Warehouse));
        afterVoid.QuantityOnHand.Thousandths.ShouldBe(10000);
        afterVoid.RawValue.ShouldBe(20000);                       // not 30000: no value from nothing
        var voided = await e.Ctx.PurchaseReturns.SingleAsync();
        voided.Status.ShouldBe(DocumentStatus.Voided);
        voided.ValuationVariance.Piastres.ShouldBe(10000);        // kept as audit history
    }
}

public class MultiLineReturnVarianceTests
{
    [Fact]
    public async Task Two_lines_of_the_same_product_see_each_others_deduction_and_the_note_matches()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var sup = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        var pid = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(new DateOnly(2026, 11, 27), sup, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 6m, 30m), new InvoiceLineInput(e.Product, e.ProductUnit, 6m, 30m)]));
        await e.Purchase.PostAsync(pid);                         // 12 / 36000
        var pid2 = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(new DateOnly(2026, 11, 27), sup, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 8m, 10m)]));
        await e.Purchase.PostAsync(pid2);                        // 20 / 44000
        var sale = await e.Draft(14m, 99m);
        await e.Sales.PostAsync(sale, new PostSalesOptions());   // stamp 30800 -> 6 / 13200
        e.Ctx.ChangeTracker.Clear();
        var lines = (await e.Ctx.PurchaseInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == pid)).Lines.OrderBy(l => l.LineNo).ToList();
        var svc = new PurchaseReturnService(
            new PurchaseReturnRepository(e.Ctx), new PurchaseInvoiceRepository(e.Ctx), new CatalogRepository(e.Ctx),
            new StockRepository(e.Ctx), new DocumentSequenceRepository(e.Ctx), new PartyPaymentRepository(e.Ctx),
            new SettingsRepository(e.Ctx), new UnitOfWork(e.Ctx), new FixedClock(DateTime.UtcNow));
        var rid = await svc.CreateDraftAsync(new CreatePurchaseReturnInput(new DateOnly(2026, 11, 30), sup, e.Warehouse, pid, null,
            [new SalesReturnLineInput(lines[0].Id, e.Product, e.ProductUnit, 3m, null), new SalesReturnLineInput(lines[1].Id, e.Product, e.ProductUnit, 3m, null)]));
        await svc.PostAsync(rid, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع"));
        e.Ctx.ChangeTracker.Clear();
        var stamps = (await e.Ctx.StockMovements.Where(m => m.MovementType == StockMovementType.PurchaseReturnIssue).ToListAsync())
            .Select(m => -m.CostAmount!.Value.Piastres).ToList();
        stamps.Sum().ShouldBe(13200);                            // never more than the pool held
        stamps.OrderBy(x => x).ToList().ShouldBe([4200, 9000]);  // second line saw the first deduction
        var pos = StockLedger.Replay(await new StockRepository(e.Ctx).GetMovementsAsync(e.Product, e.Warehouse));
        pos.RawValue.ShouldBe(0); pos.QuantityOnHand.Thousandths.ShouldBe(0);
        var ret = await e.Ctx.PurchaseReturns.SingleAsync();
        ret.Total.Piastres.ShouldBe(18000);
        ret.ValuationVariance.Piastres.ShouldBe(4800);           // total - sum of stamped issues
        (await svc.GetValuationVarianceNoteAsync(rid)).ShouldBe("فرق تقييم: المورد هيخصم 180.00 والمخزون نزل 132.00، الفرق 48.00 لصالحك");
    }
}

public class UnlinkedReturnVarianceTests
{
    private static async Task<(decimal Variance, string? Note)> RunAsync(decimal manualPrice)
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var sup = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        await e.Purchase.PostAsync(await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(new DateOnly(2026, 11, 27), sup, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 10m, 10m)])));   // 10 / 10000
        e.Ctx.ChangeTracker.Clear();
        var svc = new PurchaseReturnService(new PurchaseReturnRepository(e.Ctx), new PurchaseInvoiceRepository(e.Ctx),
            new CatalogRepository(e.Ctx), new StockRepository(e.Ctx), new DocumentSequenceRepository(e.Ctx),
            new PartyPaymentRepository(e.Ctx), new SettingsRepository(e.Ctx), new UnitOfWork(e.Ctx), new FixedClock(DateTime.UtcNow));
        var rid = await svc.CreateDraftAsync(new CreatePurchaseReturnInput(new DateOnly(2026, 11, 28), sup, e.Warehouse, null, null,
            [new SalesReturnLineInput(null, e.Product, e.ProductUnit, 10m, manualPrice)]));
        await svc.PostAsync(rid, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع"));
        e.Ctx.ChangeTracker.Clear();
        var stamp = (await e.Ctx.StockMovements.SingleAsync(m => m.MovementType == StockMovementType.PurchaseReturnIssue)).CostAmount!.Value.Piastres;
        stamp.ShouldBe(-10000);
        var ret = await e.Ctx.PurchaseReturns.SingleAsync();
        return (ret.ValuationVariance.Piastres, await svc.GetValuationVarianceNoteAsync(rid));
    }

    [Fact]
    public async Task Unlinked_manual_price_above_the_pool_share_stores_a_favourable_variance()
    {
        var (variance, note) = await RunAsync(15m);
        variance.ShouldBe(5000);
        note.ShouldBe("فرق تقييم: المورد هيخصم 150.00 والمخزون نزل 100.00، الفرق 50.00 لصالحك");
    }

    [Fact]
    public async Task Unlinked_manual_price_below_the_pool_share_stores_an_adverse_variance()
    {
        var (variance, note) = await RunAsync(6m);
        variance.ShouldBe(-4000);
        note.ShouldBe("فرق تقييم: المورد هيخصم 60.00 والمخزون نزل 100.00، الفرق 40.00 ضدك");
    }

    [Fact]
    public async Task Unlinked_manual_price_equal_to_the_pool_share_stores_no_variance()
    {
        var (variance, note) = await RunAsync(10m);
        variance.ShouldBe(0);
        note.ShouldBeNull();
    }
}

public class PurchaseReturnVarianceReportTests
{
    private static ReportsService ReportsFor(SalesPostingTests.Env e) => new(
        new CatalogRepository(e.Ctx), new SalesInvoiceRepository(e.Ctx), new PurchaseInvoiceRepository(e.Ctx),
        new PartyPaymentRepository(e.Ctx), new ExpenseRepository(e.Ctx), new ChequeRepository(e.Ctx),
        new StockRepository(e.Ctx),
        new PartyLedgerService(new CatalogRepository(e.Ctx), new SalesInvoiceRepository(e.Ctx),
            new PurchaseInvoiceRepository(e.Ctx), new PartyPaymentRepository(e.Ctx)),
        purchaseReturns: new PurchaseReturnRepository(e.Ctx));

    private static PurchaseReturnService ReturnsFor(SalesPostingTests.Env e) => new(
        new PurchaseReturnRepository(e.Ctx), new PurchaseInvoiceRepository(e.Ctx), new CatalogRepository(e.Ctx),
        new StockRepository(e.Ctx), new DocumentSequenceRepository(e.Ctx), new PartyPaymentRepository(e.Ctx),
        new SettingsRepository(e.Ctx), new UnitOfWork(e.Ctx), new FixedClock(new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc)));   // PO-71: fixed void instant = Dec 1 12:00 Cairo, deterministic cancellation business day

    private static async Task<Guid> ReturnAsync(SalesPostingTests.Env e, Guid sup, DateOnly date, decimal qty, decimal price)
    {
        var svc = ReturnsFor(e);
        var rid = await svc.CreateDraftAsync(new CreatePurchaseReturnInput(date, sup, e.Warehouse, null, null,
            [new SalesReturnLineInput(null, e.Product, e.ProductUnit, qty, price)]));
        await svc.PostAsync(rid, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع"));
        e.Ctx.ChangeTracker.Clear();
        return rid;
    }

    [Fact]
    public async Task Report_line_keeps_a_voided_variance_on_its_own_day_and_reverses_it_on_the_cancellation_day()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var sup = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        await e.Purchase.PostAsync(await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(new DateOnly(2026, 11, 20), sup, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 40m, 10m)])));      // 40 / 40000, 1000 per unit
        e.Ctx.ChangeTracker.Clear();
        var reports = ReportsFor(e);
        var from = new DateOnly(2026, 11, 25); var to = new DateOnly(2026, 11, 30);
        (await reports.GetSalesAndProfitAsync(from, to)).PurchaseReturnValuationVariance.Piastres.ShouldBe(0);   // nothing yet
        await ReturnAsync(e, sup, new DateOnly(2026, 11, 26), 10m, 15m);        // +5000 favourable
        await ReturnAsync(e, sup, new DateOnly(2026, 11, 27), 10m, 6m);         // -4000 adverse
        var voided = await ReturnAsync(e, sup, new DateOnly(2026, 11, 28), 10m, 20m);   // +10000, then voided
        await ReturnAsync(e, sup, new DateOnly(2026, 11, 29), 10m, 10m);        // exact: no variance
        await ReturnsFor(e).VoidAsync(voided, "اختبار"); e.Ctx.ChangeTracker.Clear();
        var report = await reports.GetSalesAndProfitAsync(from, to);
        report.PurchaseReturnValuationVariance.Piastres.ShouldBe(11000);         // PO-71: 5000 - 4000 + 10000; the voided return keeps its original day
        (await reports.GetSalesAndProfitAsync(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31)))
            .PurchaseReturnValuationVariance.Piastres.ShouldBe(-10000);          // PO-71: the cancellation reverses it on the void's business day (Dec 1 Cairo)
        (await reports.GetSalesAndProfitAsync(from, new DateOnly(2026, 12, 31)))
            .PurchaseReturnValuationVariance.Piastres.ShouldBe(1000);            // whole span nets to the surviving posted variance: nothing dropped
        (await reports.GetSalesAndProfitAsync(new DateOnly(2026, 11, 26), new DateOnly(2026, 11, 26)))
            .PurchaseReturnValuationVariance.Piastres.ShouldBe(5000);
    }
}
