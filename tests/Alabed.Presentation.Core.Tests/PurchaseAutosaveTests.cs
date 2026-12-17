using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using System.Text.Json;
using Alabed.Presentation.Core.Purchases;
using Alabed.Presentation.Core.Sales;
using Shouldly;
using Xunit;

/// <summary>Purchase autosave/restore (39696072): same engine as sales; raw typed texts come back exactly,
/// including a half-edited line cell and the staging row.</summary>
public class PurchaseAutosaveTests
{
    static async Task<(IHost host, PurchaseInvoiceViewModel vm, SalesAutosaveTests.FakeStore store, ProductHit hit, string file)> Setup()
    {
        var file = Path.Combine(Path.GetTempPath(), $"alabed-{Guid.NewGuid():N}.db");
        var host = AppHost.Build(file);
        await AppHost.InitializeDatabaseAsync(host.Services);
        using var s = host.Services.CreateScope();
        var cat = s.ServiceProvider.GetRequiredService<CatalogService>();
        var unit = await cat.CreateUnitAsync("قطعة");
        var p1 = await cat.CreateProductAsync("P1", "بلية", unit);
        var repo = s.ServiceProvider.GetRequiredService<Alabed.Application.Abstractions.ICatalogRepository>();
        var u1 = (await repo.GetProductWithUnitsAsync(p1))!.Units.First().Id;
        var vm = host.Services.GetRequiredService<PurchaseInvoiceViewModel>();
        await vm.LoadAsync();
        var store = new SalesAutosaveTests.FakeStore();
        vm.AutosaveStore = store; vm.AutosaveDebounce = TimeSpan.FromMilliseconds(50);
        return (host, vm, store, new ProductHit(p1, u1, "بلية", "قطعة"), file);
    }

    static void Clean(string file) { foreach (var f in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(file) + "*")) try { File.Delete(f); } catch { } }
    static Task Pause() => Task.Delay(250);
    /// <summary>Condition polling (Main-approved hardening): wait until the condition holds, bounded.
    /// The existing assertion right after still decides pass/fail with the actual value - nothing weakened.</summary>
    static async Task Until(Func<bool> cond, int timeoutMs = 5000)
    { var sw = System.Diagnostics.Stopwatch.StartNew(); while (!cond() && sw.ElapsedMilliseconds < timeoutMs) await Task.Delay(20); }


    [Fact]
    public async Task Idle_writes_nothing_then_one_write_per_pause_and_the_badge_stays_zero()
    {
        var (host, vm, store, hit, file) = await Setup();
        try
        {
            await Pause();
            store.Writes.ShouldBe(0);
            vm.AddProduct(hit);
            vm.Notes = "ملاحظة";
            await Until(() => store.Writes == 1);
            store.Writes.ShouldBe(1);
            JsonDocument.Parse(store.Files["purchase-invoice"]).RootElement.GetProperty("Lines")[0].GetProperty("ProductName").GetString().ShouldBe("بلية");
            vm.DraftCount.ShouldBe(0);
            await Pause();
            store.Writes.ShouldBe(1);
        }
        finally { host.Dispose(); Clean(file); }
    }

    [Fact]
    public async Task Restore_brings_back_raw_half_typed_texts_and_the_staging_row()
    {
        var (host, vm, store, hit, file) = await Setup();
        try
        {
            vm.AddProduct(hit);
            vm.Lines[0].QuantityText = "2.5";
            vm.Lines[0].CostText = "";                          // a half-edited cell: left blank mid-typing
            vm.PickResultCommand.Execute(hit);                  // stage a second product in the add row
            vm.AddQtyText = "4"; vm.AddPriceText = "9.75";
            vm.SupplierInvoiceNumber = "INV-77";
            vm.PaidText = "50";
            await Until(() => store.Writes > 0);
            store.Writes.ShouldBeGreaterThan(0);

            var vm2 = host.Services.GetRequiredService<PurchaseInvoiceViewModel>();
            await vm2.LoadAsync();
            vm2.AutosaveStore = store; vm2.AutosaveDebounce = TimeSpan.FromMilliseconds(50);
            await vm2.OfferAutosaveRestoreAsync();
            vm2.IsConfirmingRestore.ShouldBeTrue();
            await vm2.RestoreAutosaveCommand.ExecuteAsync(null);
            vm2.Lines.Count.ShouldBe(1);
            vm2.Lines[0].QuantityText.ShouldBe("2.5");
            vm2.Lines[0].CostText.ShouldBe("");                 // the blank cell is preserved, not coerced
            vm2.HasPendingAdd.ShouldBeTrue();
            vm2.AddQtyText.ShouldBe("4");
            vm2.AddPriceText.ShouldBe("9.75");
            vm2.SupplierInvoiceNumber.ShouldBe("INV-77");
            vm2.PaidText.ShouldBe("50");
            vm2.DraftCount.ShouldBe(0);
        }
        finally { host.Dispose(); Clean(file); }
    }

    [Fact]
    public async Task A_bound_draft_updates_in_place_and_posting_clears_the_snapshot()
    {
        var (host, vm, store, hit, file) = await Setup();
        try
        {
            using (var s = host.Services.CreateScope())
                vm.SupplierId = await s.ServiceProvider.GetRequiredService<CatalogService>().CreatePartyAsync("S1", "مورد اختبار", PartyType.Supplier);
            vm.AddProduct(hit);
            vm.Lines[0].CostText = "20";
            await vm.SaveDraftAsync();
            vm.DraftCount.ShouldBe(1);
            vm.Lines[0].QuantityText = "3";
            await Until(() => store.Files.TryGetValue("purchase-invoice", out var j) && j.Contains("6000"));   // poll the snapshot content: qty 3 x cost 2000
            vm.DraftCount.ShouldBe(1);                          // autosave adds no list entry
            var drafts = await host.Services.GetRequiredService<IPurchaseInvoiceGateway>().ListDraftsAsync();
            drafts.Count.ShouldBe(1);
            drafts[0].Total.Piastres.ShouldBe(3 * 2000);        // the same draft got the new state
            await vm.SaveAndPostAsync();
            vm.PostedNumber.ShouldNotBeNull();
            await Pause();
            store.Files.ContainsKey("purchase-invoice").ShouldBeFalse();
            store.Cleared.ShouldContain("purchase-invoice");
        }
        finally { host.Dispose(); Clean(file); }
    }
}
