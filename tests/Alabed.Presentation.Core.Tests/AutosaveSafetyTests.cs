using Alabed.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.Common;
using Alabed.Presentation.Core.Sales;
using System.Text.Json;
using Shouldly;
using Xunit;

/// <summary>
/// Autosave crash-safety gates (main's Phase-1 corrections): a failed write keeps the previous good
/// snapshot, a failed post/delete never erases recoverable work, an emptied bound draft produces no
/// recurring validation errors while the raw snapshot still captures the screen, and an invalidated
/// pending save never writes.
/// </summary>
public class AutosaveSafetyTests
{
    /// <summary>Condition polling (Main-approved hardening): wait until the condition holds, bounded.
    /// The existing assertion right after still decides pass/fail with the actual value - nothing weakened.</summary>
    static async Task Until(Func<bool> cond, int timeoutMs = 5000)
    { var sw = System.Diagnostics.Stopwatch.StartNew(); while (!cond() && sw.ElapsedMilliseconds < timeoutMs) await Task.Delay(20); }

    public class FakeStore : IAutosaveStore
    {
        public Dictionary<string, string> Files = new();
        public int Writes;
        public Task SaveAsync(string screen, string json, CancellationToken ct = default) { Interlocked.Increment(ref Writes); Files[screen] = json; return Task.CompletedTask; }
        public Task<string?> LoadAsync(string screen, CancellationToken ct = default) => Task.FromResult(Files.TryGetValue(screen, out var j) ? j : null);
        public void Clear(string screen) => Files.Remove(screen);
    }

    public sealed class FaultingStore(FakeStore inner) : IAutosaveStore
    {
        public bool Fail;
        public Task SaveAsync(string screen, string json, CancellationToken ct = default)
            => Fail ? Task.FromException(new IOException("disk full")) : inner.SaveAsync(screen, json, ct);
        public Task<string?> LoadAsync(string screen, CancellationToken ct = default) => inner.LoadAsync(screen, ct);
        public void Clear(string screen) => inner.Clear(screen);
    }

    static async Task<(IHost host, SalesInvoiceViewModel vm, FakeStore store, ProductHit hit, string file)> Setup()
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
        await TestSeed.SeedStockAsync(host.Services, p1, 1000);
        var vm = host.Services.GetRequiredService<SalesInvoiceViewModel>();
        var store = new FakeStore();
        vm.AutosaveStore = store; vm.AutosaveDebounce = TimeSpan.FromMilliseconds(50);
        return (host, vm, store, new ProductHit(p1, u1, "بلية", "قطعة"), file);
    }

    static void Clean(string file) { foreach (var f in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(file) + "*")) try { File.Delete(f); } catch { } }

    [Fact]
    public async Task A_failed_write_keeps_the_previous_good_snapshot_and_recovery_still_works()
    {
        var (host, vm, inner, hit, file) = await Setup();
        try
        {
            var store = new FaultingStore(inner);
            vm.AutosaveStore = store;
            vm.Lines.Add(new SalesLineViewModel(hit, [hit], Quantity.FromUnits(2), Money.FromPiastres(6500)));
            vm.ReceivedText = "130";
            await vm.FlushAutosaveAsync();
            inner.Files.ShouldContainKey("sales-invoice");               // the good snapshot landed
            var good = inner.Files["sales-invoice"];

            store.Fail = true;                                           // the disk starts failing
            vm.Lines[0].Quantity = Quantity.FromUnits(7);
            await Assert.ThrowsAsync<IOException>(() => vm.FlushAutosaveAsync());   // the failure reaches the shell (retry/stay-open dialog)
            inner.Files["sales-invoice"].ShouldBe(good);                 // the previous valid snapshot is untouched

            var vm2 = host.Services.GetRequiredService<SalesInvoiceViewModel>();   // fresh screen: recovery offers the good state
            vm2.AutosaveStore = store;
            await vm2.OfferAutosaveRestoreAsync();
            vm2.IsConfirmingRestore.ShouldBeTrue();
            await vm2.RestoreAutosaveCommand.ExecuteAsync(null);
            vm2.Lines.Count.ShouldBe(1);
            vm2.Lines[0].Quantity.Thousandths.ShouldBe(2000);          // the old good state, not the lost edit
        }
        finally { host.Dispose(); Clean(file); }
    }

    [Fact]
    public async Task A_failed_post_keeps_the_recoverable_work()
    {
        var (host, vm, store, hit, file) = await Setup();
        try
        {
            vm.Lines.Add(new SalesLineViewModel(hit, [hit], Quantity.FromUnits(2), Money.FromPiastres(6500)));
            await vm.SaveDraftAsync();
            await vm.FlushAutosaveAsync();
        store.Files.ShouldContainKey("sales-invoice");

        vm.Lines[0].Quantity = Quantity.FromUnits(5000);                 // more than the 1000 in stock: the post must fail
        vm.ReceivedText = "325000";                                      // paid in full, so the shortfall dialog does not intercept
        await vm.SaveAndPostAsync();
        vm.PostedNumber.ShouldBeNull();                                  // the post really failed
        vm.IsError.ShouldBeTrue();
        store.Files.ShouldContainKey("sales-invoice");                   // recoverable work survived the failed post

        vm.Lines[0].Quantity = Quantity.FromUnits(2);                    // fix and post for real
        vm.ReceivedText = "130";
        await vm.SaveAndPostAsync();
        vm.PostedNumber.ShouldNotBeNull();
        store.Files.ShouldNotContainKey("sales-invoice");                // only the successful post clears the snapshot
        }
        finally { host.Dispose(); Clean(file); }
    }

    [Fact]
    public async Task A_failed_delete_keeps_the_recoverable_work()
    {
        var (host, vm, store, hit, file) = await Setup();
        try
        {
            vm.Lines.Add(new SalesLineViewModel(hit, [hit], Quantity.FromUnits(2), Money.FromPiastres(6500)));
            await vm.SaveDraftAsync();
            vm.ReceivedText = "50";                                      // newer unsaved edits after the save
            await vm.FlushAutosaveAsync();
            store.Files.ShouldContainKey("sales-invoice");
            await vm.RefreshDraftsAsync();
            var stale = vm.Drafts.First();

            var gw = host.Services.GetRequiredService<ISalesInvoiceGateway>();
            await gw.PostAsync(stale.Id, new PostSalesOptions(ReceivedAmount: 130, AllowCreditRemainder: false));   // posted behind the screen's back

            vm.SelectedDraft = stale;
            await vm.ConfirmDeleteDraftCommand.ExecuteAsync(null);       // the delete must fail: it is posted already
            vm.IsError.ShouldBeTrue();
            store.Files.ShouldContainKey("sales-invoice");               // the failed delete erased nothing
        }
        finally { host.Dispose(); Clean(file); }
    }

    [Fact]
    public async Task An_emptied_bound_draft_skips_the_document_update_and_never_raises_recurring_validation_errors()
    {
        var (host, vm, store, hit, file) = await Setup();
        try
        {
            vm.Lines.Add(new SalesLineViewModel(hit, [hit], Quantity.FromUnits(2), Money.FromPiastres(6500)));
            await vm.SaveDraftAsync();
            var gw = host.Services.GetRequiredService<ISalesInvoiceGateway>();
            (await gw.ListDraftsAsync())[0].Total.Piastres.ShouldBe(13000);

            vm.Lines.Clear();                                            // the user wipes the lines but keeps typing elsewhere
            vm.ReceivedText = "10";
            await vm.FlushAutosaveAsync();
            vm.IsError.ShouldBeFalse();                                  // no validation error on screen
            (await gw.ListDraftsAsync())[0].Total.Piastres.ShouldBe(13000);   // the bound draft is untouched
            var snap = JsonDocument.Parse(store.Files["sales-invoice"]).RootElement;   // raw recovery still has the screen
            snap.GetProperty("Lines").GetArrayLength().ShouldBe(0);
            snap.GetProperty("ReceivedText").GetString().ShouldBe("10");

            await vm.FlushAutosaveAsync();                               // repeated autosaves stay quiet
            vm.IsError.ShouldBeFalse();
        }
        finally { host.Dispose(); Clean(file); }
    }

    [Fact]
    public async Task An_invalidated_pending_save_never_writes()
    {
        var writes = 0;
        var scheduler = new AutosaveScheduler(_ => { Interlocked.Increment(ref writes); return Task.CompletedTask; }, debounceMs: 60);
        scheduler.Touch();
        scheduler.Invalidate();                                          // posted/deleted before the pause elapsed
        await Task.Delay(300);
        writes.ShouldBe(0);                                              // the pending save died with the invalidation

        scheduler.Touch();                                               // editing after the invalidation still saves
        await Until(() => writes == 1);
        writes.ShouldBe(1);
    }
}
