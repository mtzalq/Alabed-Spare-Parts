using Microsoft.Extensions.DependencyInjection;
using Alabed.Application;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.Sales;
using Shouldly;
using Xunit;

/// Tester extras for the sales drafts screen (owner note 6).
public class DraftsScreenExtraTests
{
    static string NewFile() => Path.Combine(Path.GetTempPath(), $"alabed-{Guid.NewGuid():N}.db");
    static void Clean(string file) { foreach (var f in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(file) + "*")) try { File.Delete(f); } catch { } }

    static async Task<(Microsoft.Extensions.Hosting.IHost host, ProductHit hit)> Boot(string file)
    {
        var host = AppHost.Build(file);
        await AppHost.InitializeDatabaseAsync(host.Services);
        using var s = host.Services.CreateScope();
        var cat = s.ServiceProvider.GetRequiredService<CatalogService>();
        await cat.CreateWarehouseAsync("مخزن الاختبار");
        var unit = await cat.CreateUnitAsync("قطعة");
        var p1 = await cat.CreateProductAsync("P1", "بلية", unit);
        var repo = s.ServiceProvider.GetRequiredService<Alabed.Application.Abstractions.ICatalogRepository>();
        var u1 = (await repo.GetProductWithUnitsAsync(p1))!.Units.First().Id;
        return (host, new ProductHit(p1, u1, "بلية", "قطعة"));
    }

    [Fact]
    public async Task Drafts_and_their_count_survive_closing_and_reopening_the_program()
    {
        var file = NewFile();
        try
        {
            var (host, hit) = await Boot(file);
            var vm = host.Services.GetRequiredService<SalesInvoiceViewModel>();
            vm.Lines.Add(new SalesLineViewModel(hit, [hit], Quantity.FromUnits(2), Money.FromPiastres(1250)));
            await vm.SaveDraftAsync();
            vm.DraftCount.ShouldBe(1);
            host.Dispose();

            var host2 = AppHost.Build(file);
            await AppHost.InitializeDatabaseAsync(host2.Services);
            var vm2 = host2.Services.GetRequiredService<SalesInvoiceViewModel>();
            await vm2.RefreshDraftsAsync();
            vm2.DraftCount.ShouldBe(1);
            vm2.HasDrafts.ShouldBeTrue();
            await vm2.OpenDraftAsync(vm2.Drafts[0]);
            vm2.Lines.Single().Name.ShouldBe("بلية");
            vm2.Lines.Single().Quantity.ToUnits().ShouldBe(2m);
            vm2.IsDraft.ShouldBeTrue();
            vm2.DraftBanner.ShouldNotBeNullOrEmpty();
            host2.Dispose();
        }
        finally { Clean(file); }
    }

    [Fact]
    public async Task Deleting_the_open_draft_clears_the_screen_and_new_invoice_is_not_marked_draft()
    {
        var file = NewFile();
        try
        {
            var (host, hit) = await Boot(file);
            var vm = host.Services.GetRequiredService<SalesInvoiceViewModel>();
            vm.Lines.Add(new SalesLineViewModel(hit, [hit], Quantity.FromUnits(1), Money.FromPiastres(500)));
            await vm.SaveDraftAsync();
            vm.IsDraft.ShouldBeTrue();
            vm.AskDeleteDraftCommand.Execute(null);
            await vm.ConfirmDeleteDraftCommand.ExecuteAsync(null);
            vm.DraftCount.ShouldBe(0);
            vm.Lines.Count.ShouldBe(0);
            vm.IsDraft.ShouldBeFalse();
            vm.DraftBanner.ShouldBe("");
            vm.HasUnsavedWork.ShouldBeFalse();
            host.Dispose();
        }
        finally { Clean(file); }
    }

    [Fact]
    public async Task Draft_brief_line_has_customer_and_age_and_no_internal_ids()
    {
        var file = NewFile();
        try
        {
            var (host, hit) = await Boot(file);
            var vm = host.Services.GetRequiredService<SalesInvoiceViewModel>();
            vm.Lines.Add(new SalesLineViewModel(hit, [hit], Quantity.FromUnits(1), Money.FromPiastres(500)));
            await vm.SaveDraftAsync();
            var text = vm.Drafts.Single().Text;
            text.ShouldContain("عميل نقدي");
            text.ShouldContain("من");                     // "since" wording
            System.Text.RegularExpressions.Regex.IsMatch(text, @"[0-9a-f]{8}-[0-9a-f]{4}").ShouldBeFalse();
            System.Text.RegularExpressions.Regex.IsMatch(text, "[٠-٩]").ShouldBeFalse();   // Latin digits only
            host.Dispose();
        }
        finally { Clean(file); }
    }
}
