using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Documents;
using Alabed.Domain.Entities.Returns;
using Alabed.Domain.Entities.Stock;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>Schema18 revision-aware posted sales edit: reason, delta, immutable revisions, backend-computed diff, typed refusals.</summary>
public class PostedEditRevisionTests
{
    private sealed record Ctx(SalesPostingTests.Env E, SalesInvoiceEditService Edit, Guid SaleId, Guid LineId);

    private static async Task<Ctx> StartAsync(decimal bought = 10m, decimal sold = 4m)
    {
        var e = await SalesPostingTests.Env.CreateAsync(trackInventory: true);
        await SchemaUpgrades.UpgradeToCurrentAsync(e.Ctx);
        await PostedDocumentGuards.ApplySqliteAsync(e.Ctx);
        var supplier = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        var p = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            new DateOnly(2026, 11, 27), supplier, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, bought, 10m)]));
        await e.Purchase.PostAsync(p);
        var sale = await e.Draft(sold, 20m);
        await e.Sales.PostAsync(sale, new PostSalesOptions());
        var line = (await e.Ctx.SalesInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == sale)).Lines.Single();
        var edit = new SalesInvoiceEditService(new SalesInvoiceRepository(e.Ctx), new PurchaseInvoiceRepository(e.Ctx),
            new CatalogRepository(e.Ctx), new StockRepository(e.Ctx), new PartyPaymentRepository(e.Ctx),
            new SettingsRepository(e.Ctx), new UnitOfWork(e.Ctx),
            new FixedClock(new DateTime(2026, 11, 28, 22, 30, 0, DateTimeKind.Utc)), // 00:30 next day in Cairo
            new PostedEditGate(e.Ctx), new AuditLogRepository(e.Ctx),
            new SalesReturnRepository(e.Ctx), new InstallmentRepository(e.Ctx), new InvoiceRevisionRepository(e.Ctx));
        return new Ctx(e, edit, sale, line.Id);
    }

    private static EditPostedSalesInput Input(Ctx c, decimal qty, decimal price = 20m, DiscountKind dk = DiscountKind.None, decimal dv = 0m,
        Guid? customer = null) =>
        new(new DateOnly(2026, 11, 27), null, customer ?? c.E.Customer, null, null, null,
            [new EditPostedLineInput(c.LineId, c.E.Product, c.E.ProductUnit, qty, price, dk, dv)]);

    private static async Task<decimal> OnHand(Ctx c)
    {
        c.E.Ctx.ChangeTracker.Clear();
        return (await new InventoryService(new StockRepository(c.E.Ctx), new SettingsRepository(c.E.Ctx))
            .GetPositionAsync(c.E.Product, c.E.Warehouse)).QuantityOnHand.ToUnits();
    }

    private static async Task<PostedEditOutcome> Ok(Ctx c, EditPostedSalesInput input, string reason = "تصحيح", int? rev = null)
    {
        var cur = rev ?? (await c.Edit.LoadPostedSalesInvoiceForEditAsync(c.SaleId)).CurrentRevision;
        var o = await c.Edit.EditPostedSalesInvoiceAsync(c.SaleId, input, reason, cur);
        o.Succeeded.ShouldBeTrue(o.Refusal?.Message);
        return o;
    }

    [Fact]
    public async Task Qty_change_writes_revision1_with_delta_stock_diff_and_same_number()
    {
        var c = await StartAsync(); await using var _e = c.E;
        var open = await c.Edit.LoadPostedSalesInvoiceForEditAsync(c.SaleId);
        open.CurrentRevision.ShouldBe(0); open.Eligibility.Allowed.ShouldBeTrue();
        var number = open.Invoice.Number;

        var o = await Ok(c, Input(c, 6m), "العميل زوّد الكمية");
        o.NewRevisionNo.ShouldBe(1); o.NewTotal!.Value.Piastres.ShouldBe(12000);
        (await OnHand(c)).ShouldBe(4m);
        (await c.E.Ctx.SalesInvoices.SingleAsync()).Number.ShouldBe(number);

        var list = await c.Edit.ListRevisionsAsync(c.SaleId);
        list.Select(r => r.RevisionNo).ShouldBe([0, 1]);
        list[0].TotalAfter.Piastres.ShouldBe(8000); list[1].TotalAfter.Piastres.ShouldBe(12000);
        list[1].Reason.ShouldBe("العميل زوّد الكمية");
        list[1].AtUtc.ShouldBe(new DateTime(2026, 11, 28, 22, 30, 0));
        list[1].ShopLocalTime.ShouldBe(new DateTime(2026, 11, 29, 0, 30, 0)); // Cairo +2, shop-zone value stored

        var d = await c.Edit.GetRevisionDiffAsync(c.SaleId, 1);
        var ln = d.LineChanges.Single();
        ln.Status.ShouldBe(InvoiceLineChangeStatus.Changed);
        ln.OldQuantity!.Value.ToUnits().ShouldBe(4m); ln.NewQuantity!.Value.ToUnits().ShouldBe(6m);
        ln.OldLineTotal!.Value.Piastres.ShouldBe(8000); ln.NewLineTotal!.Value.Piastres.ShouldBe(12000);
        d.HeaderChanges.Select(h => h.Field).ShouldContain("Total");
        d.TotalBefore!.Value.Piastres.ShouldBe(8000); d.TotalAfter.Piastres.ShouldBe(12000);
        d.StockEffect.Single().QuantityDelta.ToUnits().ShouldBe(-2m);
    }

    [Fact]
    public async Task Price_change_moves_no_stock_and_diffs_price_and_total()
    {
        var c = await StartAsync(); await using var _e = c.E;
        await Ok(c, Input(c, 4m, 25m));
        (await OnHand(c)).ShouldBe(6m);
        (await c.E.Ctx.StockMovements.CountAsync(m => m.SourceDocId == c.SaleId)).ShouldBe(1);
        var ln = (await c.Edit.GetRevisionDiffAsync(c.SaleId, 1)).LineChanges.Single();
        ln.OldUnitPrice!.Value.Piastres.ShouldBe(2000); ln.NewUnitPrice!.Value.Piastres.ShouldBe(2500);
        ln.OldQuantity.ShouldBe(ln.NewQuantity);
    }

    [Fact]
    public async Task Discount_change_is_diffed()
    {
        var c = await StartAsync(); await using var _e = c.E;
        await Ok(c, Input(c, 4m, 20m, DiscountKind.Percentage, 10m));
        var d = await c.Edit.GetRevisionDiffAsync(c.SaleId, 1);
        var ln = d.LineChanges.Single();
        ln.OldDiscount.ShouldBe(string.Empty); ln.NewDiscount.ShouldBe("10%");
        ln.NewLineTotal!.Value.Piastres.ShouldBe(7200);
        d.TotalAfter.Piastres.ShouldBe(7200);
    }

    [Fact]
    public async Task Line_add_and_line_remove_are_diffed_and_stock_follows()
    {
        var c = await StartAsync(); await using var _e = c.E;
        var unit2 = await c.E.Catalog.CreateUnitAsync("علبة");
        var p2 = await c.E.Catalog.CreateProductAsync("P2", "صنف تاني", unit2);
        var pu2 = (await new CatalogRepository(c.E.Ctx).GetProductWithUnitsAsync(p2))!.Units.First().Id;
        var supplier = (await c.E.Ctx.Parties.FirstAsync(p => p.Code == "S1")).Id;
        await c.E.Purchase.PostAsync(await c.E.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            new DateOnly(2026, 11, 27), supplier, null, c.E.Warehouse, null, null, [new InvoiceLineInput(p2, pu2, 5m, 7m)])));

        // add a line
        var addIn = Input(c, 4m) with { Lines = [
            new EditPostedLineInput(c.LineId, c.E.Product, c.E.ProductUnit, 4m, 20m),
            new EditPostedLineInput(null, p2, pu2, 2m, 30m)] };
        await Ok(c, addIn);
        var d1 = await c.Edit.GetRevisionDiffAsync(c.SaleId, 1);
        d1.LineChanges.Count(l => l.Status == InvoiceLineChangeStatus.Added).ShouldBe(1);
        d1.LineChanges.Count(l => l.Status == InvoiceLineChangeStatus.Unchanged).ShouldBe(1);
        d1.TotalAfter.Piastres.ShouldBe(14000);

        // remove the original line, keep only the new one
        c.E.Ctx.ChangeTracker.Clear();
        var newLineId = (await c.E.Ctx.SalesInvoices.Include(i => i.Lines).SingleAsync()).Lines.Single(l => l.ProductId == p2).Id;
        await Ok(c, Input(c, 4m) with { Lines = [new EditPostedLineInput(newLineId, p2, pu2, 2m, 30m)] });
        var d2 = await c.Edit.GetRevisionDiffAsync(c.SaleId, 2);
        d2.LineChanges.Single(l => l.Status == InvoiceLineChangeStatus.Removed).ProductName.ShouldBe("بلية 30205");
        (await OnHand(c)).ShouldBe(10m); // original product fully back
    }

    [Fact]
    public async Task Customer_change_is_diffed_when_no_payments_or_returns()
    {
        var c = await StartAsync(); await using var _e = c.E;
        var other = await c.E.Catalog.CreatePartyAsync("C2", "عميل تاني", PartyType.Customer);
        await Ok(c, Input(c, 4m, 20m, customer: other));
        var d = await c.Edit.GetRevisionDiffAsync(c.SaleId, 1);
        var h = d.HeaderChanges.Single(x => x.Field == "Party");
        h.Old.ShouldBe("نقدي"); h.New.ShouldBe("عميل تاني");
    }

    [Fact]
    public async Task Edit_after_payment_works_and_customer_change_is_refused_typed()
    {
        var c = await StartAsync(); await using var e = c.E;
        (await e.Ctx.SalesInvoices.SingleAsync()).ApplyPaymentState(Money.FromPounds(30m));
        await e.Ctx.SaveChangesAsync();
        await Ok(c, Input(c, 5m)); // total 100 >= paid 30
        var other = await c.E.Catalog.CreatePartyAsync("C2", "عميل تاني", PartyType.Customer);
        var o = await c.Edit.EditPostedSalesInvoiceAsync(c.SaleId, Input(c, 5m, 20m, customer: other), "تغيير", 1);
        o.Succeeded.ShouldBeFalse(); o.Refusal!.Code.ShouldBe(PostedEditRefusalCode.CustomerChangeBlocked);
        // paid exceeds the new total
        var p = await c.Edit.EditPostedSalesInvoiceAsync(c.SaleId, Input(c, 1m), "تخفيض", 1);
        p.Refusal!.Code.ShouldBe(PostedEditRefusalCode.PaidExceedsTotal);
        (await c.Edit.ListRevisionsAsync(c.SaleId)).Count.ShouldBe(2); // only the successful edit
    }

    [Fact]
    public async Task Two_sequential_edits_give_revisions_1_and_2_and_the_original_stays_intact()
    {
        var c = await StartAsync(); await using var _e = c.E;
        await Ok(c, Input(c, 5m), "أولى");
        await Ok(c, Input(c, 5m, 22m), "تانية");
        var list = await c.Edit.ListRevisionsAsync(c.SaleId);
        list.Select(r => r.RevisionNo).ShouldBe([0, 1, 2]);
        list.Select(r => r.TotalAfter.Piastres).ShouldBe([8000L, 10000L, 11000L]);
        var d0 = await c.Edit.GetRevisionDiffAsync(c.SaleId, 0);
        d0.LineChanges.Single().NewQuantity!.Value.ToUnits().ShouldBe(4m); // original posting, untouched
        d0.LineChanges.Single().NewUnitPrice!.Value.Piastres.ShouldBe(2000);
        d0.LineChanges.Single().Status.ShouldBe(InvoiceLineChangeStatus.Added);
        var rows = await c.E.Ctx.InvoiceRevisions.OrderBy(r => r.RevisionNo).ToListAsync();
        rows[1].BeforeJson.ShouldBe(rows[0].AfterJson); // chain is continuous
    }

    [Fact]
    public async Task Revision_rows_cannot_be_updated_or_deleted()
    {
        var c = await StartAsync(); await using var _e = c.E;
        await Ok(c, Input(c, 5m));
        await Should.ThrowAsync<Exception>(() => c.E.Ctx.Database.ExecuteSqlRawAsync("UPDATE InvoiceRevisions SET Reason='x'"));
        await Should.ThrowAsync<Exception>(() => c.E.Ctx.Database.ExecuteSqlRawAsync("DELETE FROM InvoiceRevisions"));
        (await c.E.Ctx.InvoiceRevisions.CountAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task Refusals_are_typed_and_change_nothing()
    {
        var c = await StartAsync(); await using var _e = c.E;
        // reason required
        (await c.Edit.EditPostedSalesInvoiceAsync(c.SaleId, Input(c, 5m), "  ", 0)).Refusal!.Code.ShouldBe(PostedEditRefusalCode.ReasonRequired);
        // stale revision
        (await c.Edit.EditPostedSalesInvoiceAsync(c.SaleId, Input(c, 5m), "x", 3)).Refusal!.Code.ShouldBe(PostedEditRefusalCode.StaleRevision);
        // would go negative: balance 6, extra 7
        var neg = await c.Edit.EditPostedSalesInvoiceAsync(c.SaleId, Input(c, 11m), "x", 0);
        neg.Refusal!.Code.ShouldBe(PostedEditRefusalCode.WouldGoNegativeStock);
        neg.Refusal.ProductName.ShouldBe("بلية 30205"); neg.Refusal.AvailableQuantity!.Value.ToUnits().ShouldBe(6m);
        (await OnHand(c)).ShouldBe(6m);
        (await c.E.Ctx.InvoiceRevisions.CountAsync()).ShouldBe(0);
        (await c.E.Ctx.SalesInvoices.SingleAsync()).Total.Piastres.ShouldBe(8000);
        // voided
        await c.E.Sales.VoidAsync(c.SaleId, "غلط");
        (await c.Edit.CanEditAsync(c.SaleId)).Code.ShouldBe(PostedEditRefusalCode.IsVoided);
        (await c.Edit.EditPostedSalesInvoiceAsync(c.SaleId, Input(c, 5m), "x", 0)).Refusal!.Code.ShouldBe(PostedEditRefusalCode.IsVoided);
    }

    [Fact]
    public async Task Edit_is_refused_when_a_return_exists_even_on_other_lines()
    {
        var c = await StartAsync(); await using var _e = c.E;
        (await c.Edit.CanEditAsync(c.SaleId)).Allowed.ShouldBeTrue();
        var svc = SalesReturnTests.Service(c.E);
        var rid = await svc.CreateDraftAsync(new CreateSalesReturnInput(new DateOnly(2026, 11, 28), c.E.Customer, null, c.SaleId, null,
            [new SalesReturnLineInput(c.LineId, c.E.Product, c.E.ProductUnit, 1m, null)]));
        await svc.PostAsync(rid, new PostReturnOptions(RefundMethod.CreditBalance, "عيب"));
        var can = await c.Edit.CanEditAsync(c.SaleId);
        can.Allowed.ShouldBeFalse(); can.Code.ShouldBe(PostedEditRefusalCode.HasReturns);
        can.Message.ShouldBe("الفاتورة دي عليها مرتجعات، مينفعش تتعدل.");
        var o = await c.Edit.EditPostedSalesInvoiceAsync(c.SaleId, Input(c, 4m, 21m), "x", 0);
        o.Refusal!.Code.ShouldBe(PostedEditRefusalCode.HasReturns);
        (await c.E.Ctx.InvoiceRevisions.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task Migration_18_is_idempotent_and_fresh_schema_has_the_table()
    {
        var c = await StartAsync(); await using var _e = c.E;
        SchemaUpgrades.CurrentSchemaVersion.ShouldBe(21, "ladder top moved to step21 (transfer line index, stage 10.1 fix)");
        (await SchemaUpgrades.UpgradeToCurrentAsync(c.E.Ctx)).ShouldBe(SchemaUpgrades.CurrentSchemaVersion);
        (await SchemaUpgrades.EnsureInvoiceRevisionsAsync(c.E.Ctx)).ShouldBeTrue();
    }
}
