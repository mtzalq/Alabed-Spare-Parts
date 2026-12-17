using Microsoft.Extensions.DependencyInjection;
using Alabed.Application;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.Sales;
using Shouldly;
using Xunit;

public class DraftsScreenTests
{
    static async Task<(ServiceProvider?, IDisposable host, SalesInvoiceViewModel vm, ProductHit hit, ProductHit hit2, string file)> Setup()
    {
        var file = Path.Combine(Path.GetTempPath(), $"alabed-{Guid.NewGuid():N}.db");
        var host = AppHost.Build(file);
        await AppHost.InitializeDatabaseAsync(host.Services);
        using var s = host.Services.CreateScope();
        var cat = s.ServiceProvider.GetRequiredService<CatalogService>();
        var unit = await cat.CreateUnitAsync("قطعة");
        var p1 = await cat.CreateProductAsync("P1", "بلية", unit);
        var p2 = await cat.CreateProductAsync("P2", "كاوتش", unit);
        var repo = s.ServiceProvider.GetRequiredService<Alabed.Application.Abstractions.ICatalogRepository>();
        var u1 = (await repo.GetProductWithUnitsAsync(p1))!.Units.First().Id;
        var u2 = (await repo.GetProductWithUnitsAsync(p2))!.Units.First().Id;
        await TestSeed.SeedStockAsync(host.Services, p1, 1000);   // no-negative rule: sales need stock
        await TestSeed.SeedStockAsync(host.Services, p2, 1000);
        var vm = host.Services.GetRequiredService<SalesInvoiceViewModel>();
        return (null, host, vm, new ProductHit(p1, u1, "بلية", "قطعة"), new ProductHit(p2, u2, "كاوتش", "قطعة"), file);
    }

    static void Clean(string file) { foreach (var f in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(file) + "*")) try { File.Delete(f); } catch { } }

    [Fact]
    public async Task Save_twice_updates_the_same_draft_and_the_count_only_goes_up_for_a_new_one()
    {
        var (_, host, vm, hit, hit2, file) = await Setup();
        try
        {
            vm.Lines.Add(new SalesLineViewModel(hit, [hit], Quantity.FromUnits(2), Money.FromPiastres(6500)));
            await vm.SaveDraftAsync();
            vm.IsError.ShouldBeFalse(vm.StatusMessage); vm.DraftCount.ShouldBe(1); vm.IsDraft.ShouldBeTrue();

            await vm.SaveDraftAsync();                      // nothing changed
            vm.StatusMessage.ShouldContain("محفوظة قبل كده"); vm.DraftCount.ShouldBe(1);

            vm.Lines[0].Quantity = Quantity.FromUnits(3);   // changed: same draft updated, count stays 1
            await vm.SaveDraftAsync();
            vm.StatusMessage.ShouldContain("اتحدّثت"); vm.DraftCount.ShouldBe(1);

            vm.NewInvoice();
            vm.IsDraft.ShouldBeFalse();
            vm.Lines.Add(new SalesLineViewModel(hit2, [hit2], Quantity.FromUnits(1), Money.FromPiastres(42000)));
            await vm.SaveDraftAsync();
            vm.DraftCount.ShouldBe(2);
            vm.Drafts.Count.ShouldBe(2);
            vm.Drafts[0].Text.ShouldContain("عميل نقدي");
        }
        finally { host.Dispose(); Clean(file); }
    }

    [Fact]
    public async Task Opening_a_draft_restores_lines_and_posting_it_removes_it_from_the_list()
    {
        var (_, host, vm, hit, hit2, file) = await Setup();
        try
        {
            vm.Lines.Add(new SalesLineViewModel(hit, [hit], Quantity.FromUnits(2), Money.FromPiastres(6500)) { DiscountPercentHundredths = 500 });
            vm.InvoiceDiscountPercentHundredths = 1000;
            await vm.SaveDraftAsync();
            var total = vm.TotalText;
            vm.NewInvoice();
            vm.Lines.Count.ShouldBe(0);

            await vm.ToggleDraftListAsync();
            vm.IsDraftListOpen.ShouldBeTrue(); vm.Drafts.Count.ShouldBe(1);
            await vm.OpenDraftAsync(vm.Drafts[0]);
            vm.IsError.ShouldBeFalse(vm.StatusMessage);
            vm.Lines.Count.ShouldBe(1);
            vm.Lines[0].Quantity.ShouldBe(Quantity.FromUnits(2));
            vm.Lines[0].Price.Piastres.ShouldBe(6500);
            vm.Lines[0].DiscountPercentHundredths.ShouldBe(500);
            vm.InvoiceDiscountPercentHundredths.ShouldBe(1000);
            vm.TotalText.ShouldBe(total);
            vm.IsDraft.ShouldBeTrue(); vm.IsDraftListOpen.ShouldBeFalse();

            vm.ReceivedText = vm.TotalText;
            await vm.SaveAndPostAsync();
            vm.IsError.ShouldBeFalse(vm.StatusMessage);
            vm.PostedNumber.ShouldNotBeNull();
            vm.DraftCount.ShouldBe(0);                      // the same draft was posted, no copy left behind
            vm.IsDraft.ShouldBeFalse();
        }
        finally { host.Dispose(); Clean(file); }
    }

    [Fact]
    public async Task Unsaved_work_asks_save_discard_or_cancel_and_delete_needs_one_confirm()
    {
        var (_, host, vm, hit, hit2, file) = await Setup();
        try
        {
            vm.Lines.Add(new SalesLineViewModel(hit, [hit], Quantity.FromUnits(1), Money.FromPiastres(1000)));
            await vm.SaveDraftAsync();
            vm.NewInvoice();
            vm.Lines.Add(new SalesLineViewModel(hit2, [hit2], Quantity.FromUnits(1), Money.FromPiastres(2000)));   // unsaved
            await vm.ToggleDraftListAsync();
            await vm.OpenDraftAsync(vm.Drafts[0]);
            vm.IsConfirmingOpenDraft.ShouldBeTrue(); vm.Lines[0].Name.ShouldBe("كاوتش");     // untouched, the screen asks
            vm.CancelOpenDraftCommand.Execute(null);
            vm.IsConfirmingOpenDraft.ShouldBeFalse(); vm.Lines[0].Name.ShouldBe("كاوتش");

            await vm.OpenDraftAsync(vm.Drafts[0]);
            await vm.SaveThenOpenDraftCommand.ExecuteAsync(null);                               // saves the unsaved one as a 2nd draft, opens the first
            vm.DraftCount.ShouldBe(2); vm.Lines[0].Name.ShouldBe("بلية"); vm.IsConfirmingOpenDraft.ShouldBeFalse();

            vm.Lines[0].Quantity = Quantity.FromUnits(9);                                       // unsaved edit on the open draft
            await vm.OpenDraftAsync(vm.Drafts.First(x => !x.IsCurrent));
            vm.IsConfirmingOpenDraft.ShouldBeTrue();
            await vm.DiscardThenOpenDraftCommand.ExecuteAsync(null);
            vm.Lines.Count.ShouldBe(1); vm.Lines[0].Name.ShouldBe("كاوتش");

            vm.SelectedDraft = vm.Drafts[0];
            vm.AskDeleteDraftCommand.Execute(null);
            vm.IsConfirmingDeleteDraft.ShouldBeTrue(); vm.IsNotConfirmingDeleteDraft.ShouldBeFalse(); vm.DraftCount.ShouldBe(2);
            await vm.ConfirmDeleteDraftCommand.ExecuteAsync(null);
            vm.DraftCount.ShouldBe(1); vm.IsConfirmingDeleteDraft.ShouldBeFalse();

            vm.NewInvoice();
            await vm.SaveDraftAsync();                                                          // an empty invoice cannot be saved
            vm.IsError.ShouldBeTrue(); vm.DraftCount.ShouldBe(1);
        }
        finally { host.Dispose(); Clean(file); }
    }
}
