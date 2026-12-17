using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Domain.Common;
using Shouldly;
using Xunit;
namespace Alabed.Infrastructure.Tests;

public class SupplierInvoiceBriefTests
{
    private static Task<Guid> Draft(SalesPostingTests.Env e,Guid supplier,int day,int hour,decimal extra=0m) =>
        e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(new DateOnly(2026,11,day),supplier,"REF",e.Warehouse,null,"ملاحظة",
            [new InvoiceLineInput(e.Product,e.ProductUnit,2m,10m)],OtherCharges:extra,Time:new TimeOnly(hour,5)));

    [Fact]
    public async Task Brief_is_supplier_isolated_posted_only_newest_document_time_first_and_includes_charges()
    {
        await using var e=await SalesPostingTests.Env.CreateAsync(true);
        var s=await e.Catalog.CreatePartyAsync("S1","مورد",PartyType.Supplier);
        var other=await e.Catalog.CreatePartyAsync("S2","مورد آخر",PartyType.Supplier);
        var late=await Draft(e,s,27,15,5m);await e.Purchase.PostAsync(late);
        var early=await Draft(e,s,27,9);await e.Purchase.PostAsync(early);
        var older=await Draft(e,s,26,22);await e.Purchase.PostAsync(older);
        var another=await Draft(e,other,28,18);await e.Purchase.PostAsync(another);
        _=await Draft(e,s,28,19); // draft excluded
        var gone=await Draft(e,s,28,20);await e.Purchase.PostAsync(gone);await e.Purchase.VoidAsync(gone,"إلغاء");
        e.Ctx.ChangeTracker.Clear();
        var rows=await e.Purchase.GetSupplierInvoiceBriefAsync(s);
        rows.Select(x=>x.InvoiceId).ToArray().ShouldBe(new[]{late,early,older});
        rows[0].Time.ShouldBe(new TimeOnly(15,5));rows[0].Date.ShouldBe(new DateOnly(2026,11,27));
        rows[0].ItemCount.ShouldBe(1);rows[0].Total.Piastres.ShouldBe(2500);
        rows[0].Number.ShouldNotBeNullOrWhiteSpace();
        (await e.Purchase.GetSupplierInvoiceBriefAsync(other)).Single().InvoiceId.ShouldBe(another);
        (await e.Purchase.GetSupplierInvoiceBriefAsync(s,0)).Count.ShouldBe(1);
        (await e.Purchase.GetSupplierInvoiceBriefAsync(s,2)).Count.ShouldBe(2);
        (await e.Purchase.GetSupplierInvoiceBriefAsync(Guid.NewGuid())).ShouldBeEmpty();
    }

    [Fact]
    public async Task Preview_reads_stored_posted_lines_and_never_returns_a_draft_or_unknown_id()
    {
        await using var e=await SalesPostingTests.Env.CreateAsync(true);
        var s=await e.Catalog.CreatePartyAsync("S1","مورد",PartyType.Supplier);
        var id=await Draft(e,s,27,14,7m);await e.Purchase.PostAsync(id);
        e.Ctx.ChangeTracker.Clear();
        var invoice=(await e.Purchase.GetPostedForPreviewAsync(id))!;
        invoice.SupplierId.ShouldBe(s);invoice.SupplierInvoiceNumber.ShouldBe("REF");
        invoice.TimeUtc.ShouldBe(new TimeOnly(14,5));invoice.OtherCharges.Piastres.ShouldBe(700);
        invoice.Total.Piastres.ShouldBe(2000);invoice.GrandTotal.Piastres.ShouldBe(2700);
        invoice.Notes.ShouldBe("ملاحظة");invoice.Lines.Single().UnitCost.Piastres.ShouldBe(1000);
        invoice.Lines.Single().ProductName.ShouldBe("بلية 30205");invoice.Lines.Single().UnitName.ShouldNotBeNullOrEmpty();
        var draft=await Draft(e,s,27,14);
        (await e.Purchase.GetPostedForPreviewAsync(draft)).ShouldBeNull();
        (await e.Purchase.GetPostedForPreviewAsync(Guid.NewGuid())).ShouldBeNull();
        await e.Purchase.VoidAsync(id,"إلغاء");
        // Intentional change: the canceled snapshot stays previewable like the sales archive.
        (await e.Purchase.GetPostedForPreviewAsync(id)).ShouldNotBeNull();
    }
    [Fact]
    public async Task Canceled_purchase_snapshot_stays_previewable_while_drafts_and_unknown_ids_do_not()
    {
        await using var e=await SalesPostingTests.Env.CreateAsync(true);
        var s=await e.Catalog.CreatePartyAsync("S1","مورد",PartyType.Supplier);
        var id=await Draft(e,s,27,14,7m);await e.Purchase.PostAsync(id);
        var number=(await e.Ctx.PurchaseInvoices.SingleAsync()).Number;
        await e.Purchase.VoidAsync(id,"إلغاء");
        e.Ctx.ChangeTracker.Clear();
        var preview=(await e.Purchase.GetPostedForPreviewAsync(id))!;
        preview.Status.ShouldBe(DocumentStatus.Voided);
        preview.Number.ShouldBe(number);
        preview.VoidReason.ShouldBe("إلغاء");
        preview.SupplierInvoiceNumber.ShouldBe("REF");
        preview.TimeUtc.ShouldBe(new TimeOnly(14,5));
        preview.Total.Piastres.ShouldBe(2000);
        preview.OtherCharges.Piastres.ShouldBe(700);
        preview.GrandTotal.Piastres.ShouldBe(2700);
        preview.PaidAmount.Piastres.ShouldBe(0);
        preview.Lines.Single().UnitCost.Piastres.ShouldBe(1000);
        preview.Lines.Single().ProductName.ShouldBe("بلية 30205");
        // Read-only: previewing must not alter the canceled document.
        var before=await e.Ctx.PurchaseInvoices.SingleAsync();
        _=await e.Purchase.GetPostedForPreviewAsync(id);
        e.Ctx.ChangeTracker.Clear();
        (await e.Ctx.PurchaseInvoices.SingleAsync()).Total.ShouldBe(before.Total);
        // Brief stays posted-only, and drafts stay unreachable for preview.
        (await e.Purchase.GetSupplierInvoiceBriefAsync(s)).ShouldBeEmpty();
        var draft=await Draft(e,s,27,14);
        (await e.Purchase.GetPostedForPreviewAsync(draft)).ShouldBeNull();
        (await e.Purchase.GetPostedForPreviewAsync(Guid.NewGuid())).ShouldBeNull();
    }

}
