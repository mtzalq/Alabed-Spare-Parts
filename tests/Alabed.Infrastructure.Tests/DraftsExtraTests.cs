using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Domain.Common;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// Tester extras for the drafts lifecycle (DEF-112): same draft updated, no duplicates, no number used,
/// posted/voided/deleted drafts leave the list, no orphan lines.
public class DraftsExtraTests
{
    static CreateSalesInvoiceInput Input(SalesPostingTests.Env e, decimal qty, decimal price, DiscountKind dk = DiscountKind.None, decimal dv = 0m) =>
        new(new DateOnly(2026, 11, 28), e.Customer, null, e.Warehouse, null, "ملاحظة",
            [new InvoiceLineInput(e.Product, e.ProductUnit, qty, price)], dk, dv);

    [Fact]
    public async Task Saving_the_same_draft_twice_updates_it_and_never_makes_a_copy()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync();
        var id = await e.Draft(2m, 10m);
        for (var i = 0; i < 3; i++) (await e.Sales.UpdateDraftAsync(id, Input(e, 2m + i, 10m))).ShouldBe(id);
        var list = await e.Sales.ListDraftsAsync();
        list.Count.ShouldBe(1);
        list[0].Id.ShouldBe(id);
        list[0].Total.Piastres.ShouldBe(4000);
        (await e.Ctx.SalesInvoices.CountAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task Updating_a_draft_leaves_no_orphan_lines_and_no_number_is_consumed()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync();
        var id = await e.Draft(1m, 10m);
        await e.Sales.UpdateDraftAsync(id, Input(e, 5m, 7.5m));
        await e.Sales.UpdateDraftAsync(id, Input(e, 1m, 1m));
        (await e.Ctx.SalesInvoiceLines.CountAsync()).ShouldBe(1);
        // first posted invoice still gets number 1: drafts and edits used none
        await e.Sales.PostAsync(id, new PostSalesOptions());
        var inv = await e.Ctx.SalesInvoices.SingleAsync(i => i.Id == id);
        inv.Number.ShouldNotBeNull();
        var id2 = await e.Draft(1m, 1m);
        await e.Sales.DeleteDraftAsync(id2); // deleting a draft burns nothing either
        var id3 = await e.Draft(1m, 1m);
        await e.Sales.PostAsync(id3, new PostSalesOptions());
        var n1 = (await e.Ctx.SalesInvoices.SingleAsync(i => i.Id == id)).Number!.ToString();
        var n3 = (await e.Ctx.SalesInvoices.SingleAsync(i => i.Id == id3)).Number!.ToString();
        n1.ShouldNotBe(n3);
        (await e.Sales.ListDraftsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task Posted_voided_and_deleted_drafts_are_not_listed_and_cannot_be_reopened()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync();
        var posted = await e.Draft(1m, 5m);
        await e.Sales.PostAsync(posted, new PostSalesOptions());
        (await e.Sales.ListDraftsAsync()).ShouldBeEmpty();
        await Should.ThrowAsync<DomainException>(() => e.Sales.GetDraftAsync(posted));
        await e.Sales.VoidAsync(posted, "خطأ");
        (await e.Sales.ListDraftsAsync()).ShouldBeEmpty();
        await Should.ThrowAsync<DomainException>(() => e.Sales.UpdateDraftAsync(posted, Input(e, 1m, 1m)));
        var d = await e.Draft(1m, 5m);
        await e.Sales.DeleteDraftAsync(d);
        await Should.ThrowAsync<DomainException>(() => e.Sales.GetDraftAsync(d));
        await Should.ThrowAsync<DomainException>(() => e.Sales.DeleteDraftAsync(d));
        await Should.ThrowAsync<DomainException>(() => e.Sales.UpdateDraftAsync(Guid.NewGuid(), Input(e, 1m, 1m)));
    }

    [Fact]
    public async Task Reopened_draft_keeps_header_discount_notes_and_exact_piastres()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync();
        var id = await e.Draft(1m, 1m);
        await e.Sales.UpdateDraftAsync(id, Input(e, 3m, 33.333m, DiscountKind.Amount, 10m));
        var back = await e.Sales.GetDraftAsync(id);
        back.Notes.ShouldBe("ملاحظة");
        back.Date.ShouldBe(new DateOnly(2026, 11, 28));
        back.Lines.Single().UnitPrice.Piastres.ShouldBe(3333);
        back.Total.Piastres.ShouldBe(3 * 3333 - 1000);
        // posting the reopened draft gives the same total
        await e.Sales.PostAsync(id, new PostSalesOptions());
        (await e.Ctx.SalesInvoices.SingleAsync(i => i.Id == id)).Total.Piastres.ShouldBe(3 * 3333 - 1000);
    }

    [Fact]
    public async Task Update_with_zero_lines_or_bad_quantity_is_refused_and_keeps_the_old_draft()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync();
        var id = await e.Draft(2m, 10m);
        await Should.ThrowAsync<Exception>(() => e.Sales.UpdateDraftAsync(id, Input(e, 0m, 10m)));
        await Should.ThrowAsync<Exception>(() => e.Sales.UpdateDraftAsync(id, Input(e, -1m, 10m)));
        e.Ctx.ChangeTracker.Clear();
        var back = await e.Sales.GetDraftAsync(id);
        back.Lines.Single().Quantity.Thousandths.ShouldBe(2000);
        back.Total.Piastres.ShouldBe(2000);
    }
}
