using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.Common;
using System.Text.Json;
using Alabed.Presentation.Core.Sales;
using Shouldly;
using Xunit;

/// <summary>
/// Sales draft autosave/restore (39696072) on the real host, with a counting in-memory store.
/// Gate points: idle = zero writes, a typing burst = one write, the drafts badge never moves from
/// autosave (34720196), a bound draft updates in place, posting/deleting/starting over cannot be
/// resurrected, and the restore brings back the exact screen including the half-typed staging row.
/// </summary>
public class SalesAutosaveTests
{
    public sealed class FakeStore : IAutosaveStore
    {
        public Dictionary<string, string> Files = new();
        public int Writes;
        public List<string> Cleared = new();
        public Task SaveAsync(string screen, string json, CancellationToken ct = default) { Interlocked.Increment(ref Writes); Files[screen] = json; return Task.CompletedTask; }
        public Task<string?> LoadAsync(string screen, CancellationToken ct = default) => Task.FromResult(Files.TryGetValue(screen, out var j) ? j : null);
        public void Clear(string screen) { Cleared.Add(screen); Files.Remove(screen); }
    }

    static async Task<(IHost host, SalesInvoiceViewModel vm, FakeStore store, ProductHit hit, ProductHit hit2, string file)> Setup()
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
        await TestSeed.SeedStockAsync(host.Services, p1, 1000);
        await TestSeed.SeedStockAsync(host.Services, p2, 1000);
        var vm = host.Services.GetRequiredService<SalesInvoiceViewModel>();
        var store = new FakeStore();
        vm.AutosaveStore = store; vm.AutosaveDebounce = TimeSpan.FromMilliseconds(50);
        return (host, vm, store, new ProductHit(p1, u1, "بلية", "قطعة"), new ProductHit(p2, u2, "كاوتش", "قطعة"), file);
    }

    static void Clean(string file) { foreach (var f in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(file) + "*")) try { File.Delete(f); } catch { } }
    static Task Pause() => Task.Delay(250);   // debounce is 50ms in these tests
    /// <summary>Condition polling: wait until the condition holds, bounded.
    /// The existing assertion right after still decides pass/fail with the actual value - nothing weakened.</summary>
    static long? QuantityOfFirstLine(FakeStore store)
    {
        if (!store.Files.TryGetValue("sales-invoice", out var j)) return null;
        try { return JsonDocument.Parse(j).RootElement.GetProperty("Lines")[0].GetProperty("QuantityThousandths").GetInt64(); }
        catch { return null; }
    }

    static async Task Until(Func<bool> cond, int timeoutMs = 5000)
    { var sw = System.Diagnostics.Stopwatch.StartNew(); while (!cond() && sw.ElapsedMilliseconds < timeoutMs) await Task.Delay(20); }

    /// <summary>The saved snapshot's staged-row qty and received text (null when absent/unparseable):
    /// lets a test wait for a snapshot containing the FINAL staged state, not just any first write.</summary>
    static (string? Qty, string? Received) SnapshotState(FakeStore store)
    {
        if (!store.Files.TryGetValue("sales-invoice", out var j)) return (null, null);
        try
        {
            var r = JsonDocument.Parse(j).RootElement;
            var staged = r.GetProperty("Staged");
            return (staged.ValueKind == JsonValueKind.Object ? staged.GetProperty("QtyText").GetString() : null,
                    r.GetProperty("ReceivedText").GetString());
        }
        catch { return (null, null); }
    }


    [Fact]
    public async Task Idle_screen_writes_nothing_and_a_burst_coalesces_to_one_write_with_the_badge_at_zero()
    {
        var (host, vm, store, hit, _, file) = await Setup();
        try
        {
            await Pause();
            store.Writes.ShouldBe(0);                          // idle: no writes at all
            vm.Lines.Add(new SalesLineViewModel(hit, [hit], Quantity.FromUnits(2), Money.FromPiastres(6500)));
            for (var i = 0; i < 15; i++) vm.ReceivedText = i.ToString();   // a fast typing burst
            vm.TimeText = "2:30 م";
            await Until(() => store.Writes == 1);
            store.Writes.ShouldBe(1);                          // the whole burst is one write
            JsonDocument.Parse(store.Files["sales-invoice"]).RootElement.GetProperty("Lines")[0].GetProperty("ProductName").GetString().ShouldBe("بلية");
            vm.DraftCount.ShouldBe(0);                         // never manually saved: the badge does not move
            await vm.RefreshDraftsAsync(); vm.DraftCount.ShouldBe(0);
            await Pause();
            store.Writes.ShouldBe(1);                          // unchanged state: no more writes
            vm.ReceivedText = "100";
            await Until(() => store.Writes == 2);
            store.Writes.ShouldBe(2);                          // one write per pause, bounded
        }
        finally { host.Dispose(); Clean(file); }
    }

    [Fact]
    public async Task A_bound_draft_updates_in_place_and_the_badge_never_moves()
    {
        var (host, vm, store, hit, _, file) = await Setup();
        try
        {
            vm.Lines.Add(new SalesLineViewModel(hit, [hit], Quantity.FromUnits(2), Money.FromPiastres(6500)));
            await vm.SaveDraftAsync();
            vm.DraftCount.ShouldBe(1);
            var writesAfterManualSave = store.Writes;
            vm.Lines[0].Quantity = Quantity.FromUnits(5);
            await Until(() => store.Writes == writesAfterManualSave + 1);
            store.Writes.ShouldBe(writesAfterManualSave + 1);
            vm.DraftCount.ShouldBe(1);                         // autosave never adds a list entry
            var drafts = await host.Services.GetRequiredService<ISalesInvoiceGateway>().ListDraftsAsync();
            drafts.Count.ShouldBe(1);
            drafts[0].Total.Piastres.ShouldBe(5 * 6500);       // the same draft got the new state
        }
        finally { host.Dispose(); Clean(file); }
    }

    [Fact]
    public async Task Posting_clears_the_snapshot_and_a_pending_save_cannot_resurrect_it()
    {
        var (host, vm, store, hit, _, file) = await Setup();
        try
        {
            vm.Lines.Add(new SalesLineViewModel(hit, [hit], Quantity.FromUnits(2), Money.FromPiastres(6500)));
            await Until(() => store.Files.ContainsKey("sales-invoice"));
            store.Files.ContainsKey("sales-invoice").ShouldBeTrue();
            vm.ReceivedText = "130";
            await vm.SaveAndPostAsync();
            vm.PostedNumber.ShouldNotBeNull();
            await Pause();
            store.Files.ContainsKey("sales-invoice").ShouldBeFalse();   // cleared, and no pending save rewrote it
            store.Cleared.ShouldContain("sales-invoice");
        }
        finally { host.Dispose(); Clean(file); }
    }

    [Fact]
    public async Task NewInvoice_clears_the_snapshot()
    {
        var (host, vm, store, hit, _, file) = await Setup();
        try
        {
            vm.Lines.Add(new SalesLineViewModel(hit, [hit], Quantity.FromUnits(1), Money.FromPiastres(6500)));
            await Until(() => store.Files.ContainsKey("sales-invoice"));
            store.Files.ContainsKey("sales-invoice").ShouldBeTrue();
            vm.NewInvoice();
            await Pause();
            store.Files.ContainsKey("sales-invoice").ShouldBeFalse();
            store.Cleared.ShouldContain("sales-invoice");
        }
        finally { host.Dispose(); Clean(file); }
    }

    [Fact]
    public async Task Restore_rebuilds_committed_lines_the_half_typed_staging_row_and_the_header()
    {
        var (host, vm, store, hit, hit2, file) = await Setup();
        try
        {
            vm.Lines.Add(new SalesLineViewModel(hit, [hit], Quantity.FromUnits(2), Money.FromPiastres(6500)) { DiscountPercentHundredths = 500 });
            await vm.BeginAddAsync(hit2);
            vm.AddQtyText = "3"; vm.AddPriceText = "12.5";     // half-typed staging row
            vm.ReceivedText = "10";
            await Until(() => SnapshotState(store) == ("3", "10"));   // a snapshot containing the final staged state, not a mid-sequence first write
            store.Writes.ShouldBeGreaterThan(0);

            var vm2 = host.Services.GetRequiredService<SalesInvoiceViewModel>();
            vm2.AutosaveStore = store; vm2.AutosaveDebounce = TimeSpan.FromMilliseconds(50);
            await vm2.OfferAutosaveRestoreAsync();
            vm2.IsConfirmingRestore.ShouldBeTrue();
            await vm2.RestoreAutosaveCommand.ExecuteAsync(null);
            vm2.Lines.Count.ShouldBe(1);
            vm2.Lines[0].Quantity.ShouldBe(Quantity.FromUnits(2));
            vm2.Lines[0].Price.Piastres.ShouldBe(6500);
            vm2.Lines[0].DiscountPercentHundredths.ShouldBe(500);
            vm2.HasPendingAdd.ShouldBeTrue();                  // the staging row came back exactly
            vm2.AddQtyText.ShouldBe("3");
            vm2.AddPriceText.ShouldBe("12.5");
            vm2.ReceivedText.ShouldBe("10");
            vm2.IsDraft.ShouldBeFalse();                       // never manually saved: no draft banner, no list entry
            vm2.DraftCount.ShouldBe(0);
        }
        finally { host.Dispose(); Clean(file); }
    }

    [Fact]
    public async Task Restore_of_a_bound_draft_keeps_its_identity_and_shows_the_banner()
    {
        var (host, vm, store, hit, _, file) = await Setup();
        try
        {
            vm.Lines.Add(new SalesLineViewModel(hit, [hit], Quantity.FromUnits(2), Money.FromPiastres(6500)));
            await vm.SaveDraftAsync();
            vm.Lines[0].Quantity = Quantity.FromUnits(4);
            // The dependency: the restore reads whatever snapshot is stored when it runs, and the autosave is debounced. Wait until the stored
            // snapshot's first line really holds the NEW quantity. (The old check searched the JSON text for "4000", which can also match inside a GUID.)
            await Until(() => QuantityOfFirstLine(store) == 4000);

            var vm2 = host.Services.GetRequiredService<SalesInvoiceViewModel>();
            vm2.AutosaveStore = store; vm2.AutosaveDebounce = TimeSpan.FromMilliseconds(50);
            await vm2.OfferAutosaveRestoreAsync();
            vm2.IsConfirmingRestore.ShouldBeTrue();
            await vm2.RestoreAutosaveCommand.ExecuteAsync(null);
            vm2.IsDraft.ShouldBeTrue();
            vm2.DraftBanner.ShouldBe("مسودة محفوظة (لسه متترحلتش)");
            vm2.Lines[0].Quantity.ShouldBe(Quantity.FromUnits(4));
            vm2.Lines[0].Quantity = Quantity.FromUnits(6);
            await vm2.SaveDraftAsync();                        // still the same draft: the count stays 1
            vm2.DraftCount.ShouldBe(1);
        }
        finally { host.Dispose(); Clean(file); }
    }

    [Fact]
    public async Task Discard_drops_the_unsaved_work_for_good()
    {
        var (host, vm, store, hit, _, file) = await Setup();
        try
        {
            vm.Lines.Add(new SalesLineViewModel(hit, [hit], Quantity.FromUnits(1), Money.FromPiastres(6500)));
            await Until(() => store.Files.ContainsKey("sales-invoice"));
            var vm2 = host.Services.GetRequiredService<SalesInvoiceViewModel>();
            vm2.AutosaveStore = store; vm2.AutosaveDebounce = TimeSpan.FromMilliseconds(50);
            await vm2.OfferAutosaveRestoreAsync();
            vm2.IsConfirmingRestore.ShouldBeTrue();
            vm2.DiscardAutosaveCommand.Execute(null);
            vm2.IsConfirmingRestore.ShouldBeFalse();
            store.Files.ContainsKey("sales-invoice").ShouldBeFalse();
            var vm3 = host.Services.GetRequiredService<SalesInvoiceViewModel>();
            vm3.AutosaveStore = store;
            await vm3.OfferAutosaveRestoreAsync();
            vm3.IsConfirmingRestore.ShouldBeFalse();           // nothing offered again
        }
        finally { host.Dispose(); Clean(file); }
    }

    [Fact]
    public async Task Flush_on_exit_saves_immediately()
    {
        var (host, vm, store, hit, _, file) = await Setup();
        try
        {
            vm.Lines.Add(new SalesLineViewModel(hit, [hit], Quantity.FromUnits(1), Money.FromPiastres(6500)));
            await vm.FlushAutosaveAsync();                     // no pause needed
            store.Writes.ShouldBe(1);
            JsonDocument.Parse(store.Files["sales-invoice"]).RootElement.GetProperty("Lines")[0].GetProperty("ProductName").GetString().ShouldBe("بلية");
        }
        finally { host.Dispose(); Clean(file); }
    }
}
