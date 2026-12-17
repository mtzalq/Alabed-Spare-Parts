using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Documents;
using Alabed.Domain.Services;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>
/// E6/E7/E8 at the surface the posted-edit screen will call (E2): can this invoice be edited, why not, does a
/// reasonless edit change nothing, and after a real edit does the shop see a revision row with its reason and a
/// before/after diff. The engine existed; these probes pin the contract the screen depends on.
/// </summary>
public class PostedEditScreenContractProbesTests
{
    private sealed record Env(
        AlabedDbContext Ctx, SalesInvoiceService Sales, SalesInvoiceEditService Edits, PurchaseInvoiceEditService PurEdits,
        Guid Warehouse, Guid Customer, Guid Supplier, Guid Product, Guid ProductUnit, Guid PostedPurchase);

    private static async Task<Env> CreateAsync()
    {
        var conn = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        var c = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(conn).Options);
        await c.Database.EnsureCreatedAsync();
        var clock = new FixedClock(new DateTime(2026, 12, 10, 10, 0, 0, DateTimeKind.Utc));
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
        var edits = new SalesInvoiceEditService(sales, pur, cat, stock, pays, set, uow, clock, new AllowAllGate(),
            new AuditLogRepository(c), new SalesReturnRepository(c), new InstallmentRepository(c), new InvoiceRevisionRepository(c));
        var purEdits = new PurchaseInvoiceEditService(pur, cat, stock, pays, set, uow, clock, new AllowAllGate(),
            new AuditLogRepository(c), new PurchaseReturnRepository(c), new InvoiceRevisionRepository(c));

        var wh = await catalog.CreateWarehouseAsync("الرئيسي");
        var unit = await catalog.CreateUnitAsync("قطعة");
        var customer = await catalog.CreatePartyAsync("C1", "عميل", PartyType.Customer);
        var supplier = await catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        var prod = await catalog.CreateProductAsync("P1", "بلية", unit);
        var pu = (await cat.GetProductWithUnitsAsync(prod))!.Units.First().Id;

        var pid = await purSvc.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            new DateOnly(2026, 12, 1), supplier, null, wh, null, null, [new InvoiceLineInput(prod, pu, 500m, 6m)]));
        await purSvc.PostAsync(pid);
        return new Env(c, salesSvc, edits, purEdits, wh, customer, supplier, prod, pu, pid);
    }

    private sealed class AllowAllGate : IPostedEditGate
    {
        public Task RunAsync(Func<Task> work, CancellationToken ct = default) => work();
    }

    [Fact]
    public async Task eligibility_says_yes_to_a_posted_invoice_and_no_to_a_draft_with_the_reason()
    {
        var e = await CreateAsync();
        var day = new DateOnly(2026, 12, 2);

        var draft = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            day, e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 5m, 10m)]));
        var draftView = await e.Edits.LoadPostedSalesInvoiceForEditAsync(draft);
        draftView.Eligibility.Allowed.ShouldBeFalse();
        draftView.Eligibility.Code.ShouldBe(PostedEditRefusalCode.NotPosted);
        draftView.Eligibility.Message.ShouldBe("التعديل على الفواتير المرحلة بس. المسودات تتعدل من شاشة المسودات.");

        await e.Sales.PostAsync(draft, new PostSalesOptions());
        var posted = await e.Edits.LoadPostedSalesInvoiceForEditAsync(draft);
        posted.Eligibility.Allowed.ShouldBeTrue();
        posted.CurrentRevision.ShouldBe(0);
    }

    [Fact]
    public async Task an_edit_without_a_reason_changes_nothing_and_writes_no_revision()
    {
        var e = await CreateAsync();
        var day = new DateOnly(2026, 12, 2);
        var sid = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            day, e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 5m, 10m)]));
        await e.Sales.PostAsync(sid, new PostSalesOptions());
        var lineId = (await e.Ctx.SalesInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == sid)).Lines.Single().Id;
        var totalBefore = (await e.Ctx.SalesInvoices.AsNoTracking().SingleAsync(i => i.Id == sid)).Total.Piastres;

        var outcome = await e.Edits.EditPostedSalesInvoiceAsync(sid, new EditPostedSalesInput(
            day, null, e.Customer, null, null, null,
            [new EditPostedLineInput(lineId, e.Product, e.ProductUnit, 6m, 10m)]), "", 0);

        outcome.Succeeded.ShouldBeFalse();
        outcome.Refusal!.Code.ShouldBe(PostedEditRefusalCode.ReasonRequired);
        (await e.Ctx.SalesInvoices.AsNoTracking().SingleAsync(i => i.Id == sid)).Total.Piastres.ShouldBe(totalBefore);
        (await e.Edits.ListRevisionsAsync(sid)).Count.ShouldBe(1);       // revision 0 only
    }

    [Fact]
    public async Task a_real_edit_writes_a_revision_with_its_reason_and_a_before_after_diff()
    {
        var e = await CreateAsync();
        var day = new DateOnly(2026, 12, 2);
        var sid = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            day, e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 5m, 10m)]));
        await e.Sales.PostAsync(sid, new PostSalesOptions());
        var lineId = (await e.Ctx.SalesInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == sid)).Lines.Single().Id;

        const string reason = "العميل طلب 6 مش 5";
        var outcome = await e.Edits.EditPostedSalesInvoiceAsync(sid, new EditPostedSalesInput(
            day, null, e.Customer, null, null, null,
            [new EditPostedLineInput(lineId, e.Product, e.ProductUnit, 6m, 10m)]), reason, 0);

        outcome.Succeeded.ShouldBeTrue();
        outcome.NewRevisionNo.ShouldBe(1);
        outcome.NewTotal!.Value.Piastres.ShouldBe(6000);

        var revisions = await e.Edits.ListRevisionsAsync(sid);
        revisions.Count.ShouldBe(2);
        revisions[0].RevisionNo.ShouldBe(0);                              // the state as posted
        revisions[1].Reason.ShouldBe(reason);
        revisions[1].TotalAfter.Piastres.ShouldBe(6000);
        (await e.Edits.GetRevisionLabelAsync(sid)).ShouldBe("معدّلة (تعديل رقم 1)");

        var diff = await e.Edits.GetRevisionDiffAsync(sid, 1);
        diff.Reason.ShouldBe(reason);
        diff.TotalAfter.Piastres.ShouldBe(6000);
        var line = diff.LineChanges.Single(x => x.Status == InvoiceLineChangeStatus.Changed);
        line.OldQuantity!.Value.Thousandths.ShouldBe(5000);
        line.NewQuantity!.Value.Thousandths.ShouldBe(6000);
        line.OldLineTotal!.Value.Piastres.ShouldBe(5000);
        line.NewLineTotal!.Value.Piastres.ShouldBe(6000);
        // A sale increase issues one more unit: the diff says stock went DOWN by 1, not up.
        diff.StockEffect.Sum(x => x.QuantityDelta.Thousandths).ShouldBe(-1000);
    }

    [Fact]
    public async Task the_purchase_screen_gets_the_same_contract_and_a_receipt_shows_stock_going_up()
    {
        var e = await CreateAsync();
        var day = new DateOnly(2026, 12, 2);

        var view = await e.PurEdits.LoadPostedPurchaseInvoiceForEditAsync(e.PostedPurchase);
        view.Eligibility.Allowed.ShouldBeTrue();
        view.CurrentRevision.ShouldBe(0);

        var lineId = (await e.Ctx.PurchaseInvoices.Include(i => i.Lines)
            .SingleAsync(i => i.Id == e.PostedPurchase)).Lines.Single().Id;

        var outcome = await e.PurEdits.EditPostedPurchaseInvoiceAsync(e.PostedPurchase, new EditPostedPurchaseInput(
            day, null, e.Supplier, "A-1", null, null,
            [new EditPostedPurchaseLineInput(lineId, e.Product, e.ProductUnit, 600m, 6m)]), "المورد بعت 600", 0);

        outcome.Succeeded.ShouldBeTrue(outcome.Refusal?.Message);
        outcome.NewRevisionNo.ShouldBe(1);
        outcome.NewTotal!.Value.Piastres.ShouldBe(360000);

        var revisions = await e.PurEdits.ListRevisionsAsync(e.PostedPurchase);
        revisions.Count.ShouldBe(2);
        revisions[1].Reason.ShouldBe("المورد بعت 600");
        (await e.PurEdits.GetRevisionLabelAsync(e.PostedPurchase)).ShouldBe("معدّلة (تعديل رقم 1)");

        var diff = await e.PurEdits.GetRevisionDiffAsync(e.PostedPurchase, 1);
        diff.TotalBefore!.Value.Piastres.ShouldBe(300000);
        diff.TotalAfter.Piastres.ShouldBe(360000);
        // A purchase increase receives 100 more units: stock on hand goes UP by 100.
        diff.StockEffect.Sum(x => x.QuantityDelta.Thousandths).ShouldBe(100000);
    }
}
