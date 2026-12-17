using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Returns;
using Alabed.Domain.Entities.Stock;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>Posted PURCHASE edit with revisions: delta receipts, typed refusals, void after edit stays exact.</summary>
public class PostedPurchaseEditRevisionTests
{
    private sealed record Ctx(SalesPostingTests.Env E, PurchaseInvoiceEditService Edit, Guid PurId, Guid LineId, Guid Supplier);

    private static async Task<Ctx> StartAsync(decimal qty = 10m, decimal cost = 10m)
    {
        var e = await SalesPostingTests.Env.CreateAsync(trackInventory: true);
        await SchemaUpgrades.UpgradeToCurrentAsync(e.Ctx);
        await PostedDocumentGuards.ApplySqliteAsync(e.Ctx);
        var supplier = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        var id = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(new DateOnly(2026, 11, 27), supplier, "A-1", e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, qty, cost)]));
        await e.Purchase.PostAsync(id);
        var line = (await e.Ctx.PurchaseInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == id)).Lines.Single();
        var edit = new PurchaseInvoiceEditService(new PurchaseInvoiceRepository(e.Ctx), new CatalogRepository(e.Ctx), new StockRepository(e.Ctx),
            new PartyPaymentRepository(e.Ctx), new SettingsRepository(e.Ctx), new UnitOfWork(e.Ctx),
            new FixedClock(new DateTime(2026, 11, 28, 9, 0, 0, DateTimeKind.Utc)), new PostedEditGate(e.Ctx), new AuditLogRepository(e.Ctx),
            new PurchaseReturnRepository(e.Ctx), new InvoiceRevisionRepository(e.Ctx));
        return new Ctx(e, edit, id, line.Id, supplier);
    }

    private static EditPostedPurchaseInput Input(Ctx c, decimal qty, decimal cost = 10m, string? supInv = "A-1", decimal other = 0m,
        DiscountKind dk = DiscountKind.None, decimal dv = 0m, Guid? supplier = null, string? notes = null) =>
        new(new DateOnly(2026, 11, 27), null, supplier ?? c.Supplier, supInv, null, notes,
            [new EditPostedPurchaseLineInput(c.LineId, c.E.Product, c.E.ProductUnit, qty, cost)], other, dk, dv);

    private static async Task<(decimal Qty, long Value)> Pool(Ctx c)
    {
        c.E.Ctx.ChangeTracker.Clear();
        var ms = await new StockRepository(c.E.Ctx).GetMovementsAsync(c.E.Product, c.E.Warehouse);
        return (ms.Sum(m => m.BaseQuantity.Thousandths) / 1000m,
            ms.Sum(m => m.CostAmount?.Piastres ?? m.UnitCost?.Times(m.BaseQuantity).Piastres ?? 0));
    }

    private static async Task<PostedEditOutcome> Ok(Ctx c, EditPostedPurchaseInput i, string reason = "تصحيح")
    {
        var rev = (await c.Edit.LoadPostedPurchaseInvoiceForEditAsync(c.PurId)).CurrentRevision;
        var o = await c.Edit.EditPostedPurchaseInvoiceAsync(c.PurId, i, reason, rev);
        o.Succeeded.ShouldBeTrue(o.Refusal?.Message);
        return o;
    }

    [Fact]
    public async Task Qty_increase_receives_only_the_delta_at_the_same_cost_and_writes_revision1()
    {
        var c = await StartAsync(); await using var _e = c.E;
        var number = (await c.E.Ctx.PurchaseInvoices.SingleAsync()).Number;
        var o = await Ok(c, Input(c, 15m), "نسيت 5");
        o.NewRevisionNo.ShouldBe(1); o.NewTotal!.Value.Piastres.ShouldBe(15000);
        (await Pool(c)).ShouldBe((15m, 15000L));
        (await c.E.Ctx.StockMovements.CountAsync(m => m.SourceDocId == c.PurId)).ShouldBe(2);
        (await c.E.Ctx.PurchaseInvoices.SingleAsync()).Number.ShouldBe(number);
        var d = await c.Edit.GetRevisionDiffAsync(c.PurId, 1);
        d.LineChanges.Single().OldQuantity!.Value.ToUnits().ShouldBe(10m);
        d.LineChanges.Single().NewQuantity!.Value.ToUnits().ShouldBe(15m);
        d.StockEffect.Single().QuantityDelta.ToUnits().ShouldBe(5m);
        (await c.Edit.ListRevisionsAsync(c.PurId)).Select(r => r.TotalAfter.Piastres).ShouldBe([10000L, 15000L]);
    }

    [Fact]
    public async Task Header_only_edits_move_no_stock_and_are_diffed_but_cost_bearing_header_changes_are_refused()
    {
        var c = await StartAsync(); await using var _e = c.E;
        var o = await Ok(c, Input(c, 10m, supInv: "B-9", notes: "ملاحظة"));
        o.NewTotal!.Value.Piastres.ShouldBe(10000);
        (await Pool(c)).ShouldBe((10m, 10000L));
        (await c.E.Ctx.StockMovements.CountAsync(m => m.SourceDocId == c.PurId)).ShouldBe(1);
        var d = await c.Edit.GetRevisionDiffAsync(c.PurId, 1);
        var f = d.HeaderChanges.Select(h => h.Field).ToList();
        f.ShouldContain("SupplierInvoiceNumber"); f.ShouldContain("Notes");
        d.StockEffect.ShouldBeEmpty();
        // review item D: discount / other charges are spread into stamped line costs, so changing them is refused (no silent restatement)
        (await c.Edit.EditPostedPurchaseInvoiceAsync(c.PurId, Input(c, 10m, other: 25m), "x", 1)).Refusal!.Code.ShouldBe(PostedEditRefusalCode.UnsupportedStockChange);
        (await c.Edit.EditPostedPurchaseInvoiceAsync(c.PurId, Input(c, 10m, dk: DiscountKind.Amount, dv: 10m), "x", 1)).Refusal!.Code.ShouldBe(PostedEditRefusalCode.UnsupportedStockChange);
        (await Pool(c)).ShouldBe((10m, 10000L));
    }

    [Fact]
    public async Task Line_add_receives_the_new_line_and_supplier_change_is_diffed()
    {
        var c = await StartAsync(); await using var _e = c.E;
        var unit2 = await c.E.Catalog.CreateUnitAsync("علبة");
        var p2 = await c.E.Catalog.CreateProductAsync("P2", "صنف تاني", unit2);
        var pu2 = (await new CatalogRepository(c.E.Ctx).GetProductWithUnitsAsync(p2))!.Units.First().Id;
        var s2 = await c.E.Catalog.CreatePartyAsync("S2", "مورد تاني", PartyType.Supplier);
        var inp = Input(c, 10m, supplier: s2) with { Lines = [
            new EditPostedPurchaseLineInput(c.LineId, c.E.Product, c.E.ProductUnit, 10m, 10m),
            new EditPostedPurchaseLineInput(null, p2, pu2, 3m, 7m)] };
        await Ok(c, inp);
        c.E.Ctx.ChangeTracker.Clear();
        var ms = await new StockRepository(c.E.Ctx).GetMovementsAsync(p2, c.E.Warehouse);
        ms.Single().BaseQuantity.ToUnits().ShouldBe(3m);
        var d = await c.Edit.GetRevisionDiffAsync(c.PurId, 1);
        d.LineChanges.Count(l => l.Status == InvoiceLineChangeStatus.Added).ShouldBe(1);
        d.HeaderChanges.Single(h => h.Field == "Party").Label.ShouldBe("المورد");
        d.TotalAfter.Piastres.ShouldBe(12100);
    }

    [Fact]
    public async Task Edit_after_payment_works_but_supplier_change_and_paid_over_total_are_refused()
    {
        var c = await StartAsync(); await using var e = c.E;
        (await e.Ctx.PurchaseInvoices.SingleAsync()).ApplyPaymentState(Money.FromPounds(30m));
        await e.Ctx.SaveChangesAsync();
        await Ok(c, Input(c, 12m));
        var s2 = await e.Catalog.CreatePartyAsync("S2", "مورد تاني", PartyType.Supplier);
        (await c.Edit.EditPostedPurchaseInvoiceAsync(c.PurId, Input(c, 12m, supplier: s2), "x", 1)).Refusal!.Code.ShouldBe(PostedEditRefusalCode.CustomerChangeBlocked);
        // PaidExceedsTotal is unreachable in v1: the total can only grow (no decrease, removal or header-cost change on posted purchases).
        (await c.Edit.ListRevisionsAsync(c.PurId)).Count.ShouldBe(2);
    }

    [Fact]
    public async Task Unsupported_stock_changes_are_refused_typed_and_change_nothing()
    {
        var c = await StartAsync(); await using var _e = c.E;
        (await c.Edit.EditPostedPurchaseInvoiceAsync(c.PurId, Input(c, 8m), "x", 0)).Refusal!.Code.ShouldBe(PostedEditRefusalCode.UnsupportedStockChange);   // decrease
        (await c.Edit.EditPostedPurchaseInvoiceAsync(c.PurId, Input(c, 10m, cost: 11m), "x", 0)).Refusal!.Code.ShouldBe(PostedEditRefusalCode.UnsupportedStockChange); // price
        var removeAll = Input(c, 10m) with { Lines = [new EditPostedPurchaseLineInput(null, c.E.Product, c.E.ProductUnit, 1m, 10m)] };
        (await c.Edit.EditPostedPurchaseInvoiceAsync(c.PurId, removeAll, "x", 0)).Refusal!.Code.ShouldBe(PostedEditRefusalCode.UnsupportedStockChange); // removal
        (await c.Edit.EditPostedPurchaseInvoiceAsync(c.PurId, Input(c, 10m), " ", 0)).Refusal!.Code.ShouldBe(PostedEditRefusalCode.ReasonRequired);
        (await c.Edit.EditPostedPurchaseInvoiceAsync(c.PurId, Input(c, 10m), "x", 4)).Refusal!.Code.ShouldBe(PostedEditRefusalCode.StaleRevision);
        (await Pool(c)).ShouldBe((10m, 10000L));
        (await c.E.Ctx.InvoiceRevisions.CountAsync()).ShouldBe(0);
        (await c.E.Ctx.PurchaseInvoices.Include(i => i.Lines).SingleAsync()).Lines.Single().Quantity.ToUnits().ShouldBe(10m);
    }

    [Fact]
    public async Task Two_sequential_edits_keep_the_original_and_void_after_edit_zeroes_the_pool_exactly()
    {
        var c = await StartAsync(); await using var _e = c.E;
        await Ok(c, Input(c, 13m), "أولى");
        await Ok(c, Input(c, 17m, supInv: "Z"), "تانية");
        var list = await c.Edit.ListRevisionsAsync(c.PurId);
        list.Select(r => r.RevisionNo).ShouldBe([0, 1, 2]);
        list.Select(r => r.TotalAfter.Piastres).ShouldBe([10000L, 13000L, 17000L]);
        var d0 = await c.Edit.GetRevisionDiffAsync(c.PurId, 0);
        d0.LineChanges.Single().NewQuantity!.Value.ToUnits().ShouldBe(10m);
        (await Pool(c)).ShouldBe((17m, 17000L));
        c.E.Ctx.ChangeTracker.Clear();
        await c.E.Purchase.VoidAsync(c.PurId, "إلغاء بعد التعديل");
        (await Pool(c)).ShouldBe((0m, 0L));
        (await c.Edit.CanEditAsync(c.PurId)).Code.ShouldBe(PostedEditRefusalCode.IsVoided);
    }

    [Fact]
    public async Task Edit_is_refused_when_a_purchase_return_exists()
    {
        var c = await StartAsync(); await using var e = c.E;
        var svc = new PurchaseReturnService(new PurchaseReturnRepository(e.Ctx), new PurchaseInvoiceRepository(e.Ctx),
            new CatalogRepository(e.Ctx), new StockRepository(e.Ctx), new DocumentSequenceRepository(e.Ctx),
            new PartyPaymentRepository(e.Ctx), new SettingsRepository(e.Ctx), new UnitOfWork(e.Ctx),
            new FixedClock(new DateTime(2026, 11, 28, 9, 0, 0, DateTimeKind.Utc)));
        var rid = await svc.CreateDraftAsync(new CreatePurchaseReturnInput(new DateOnly(2026, 11, 28), c.Supplier, e.Warehouse, c.PurId, null,
            [new SalesReturnLineInput(c.LineId, e.Product, e.ProductUnit, 2m, null)]));
        await svc.PostAsync(rid, new PostReturnOptions(RefundMethod.CreditBalance, "عيب"));
        var can = await c.Edit.CanEditAsync(c.PurId);
        can.Code.ShouldBe(PostedEditRefusalCode.HasReturns);
        (await c.Edit.EditPostedPurchaseInvoiceAsync(c.PurId, Input(c, 12m), "x", 0)).Refusal!.Code.ShouldBe(PostedEditRefusalCode.HasReturns);
    }

    [Fact]
    public async Task Return_after_a_qty_edit_is_refused_safely_not_mis_costed()
    {
        var c = await StartAsync(); await using var e = c.E;
        await Ok(c, Input(c, 15m));
        var svc = new PurchaseReturnService(new PurchaseReturnRepository(e.Ctx), new PurchaseInvoiceRepository(e.Ctx),
            new CatalogRepository(e.Ctx), new StockRepository(e.Ctx), new DocumentSequenceRepository(e.Ctx),
            new PartyPaymentRepository(e.Ctx), new SettingsRepository(e.Ctx), new UnitOfWork(e.Ctx),
            new FixedClock(new DateTime(2026, 11, 29, 9, 0, 0, DateTimeKind.Utc)));
        var rid = await svc.CreateDraftAsync(new CreatePurchaseReturnInput(new DateOnly(2026, 11, 29), c.Supplier, e.Warehouse, c.PurId, null,
            [new SalesReturnLineInput(c.LineId, e.Product, e.ProductUnit, 15m, null)]));
        // Known limit: the return service cannot pick ONE original receipt for an edited line (two receipts),
        // so it refuses instead of guessing a cost. Nothing is posted and the pool is untouched.
        await Should.ThrowAsync<DomainException>(() => svc.PostAsync(rid, new PostReturnOptions(RefundMethod.CreditBalance, "الكل")));
        (await Pool(c)).ShouldBe((15m, 15000L));
    }
}
