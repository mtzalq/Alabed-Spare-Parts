// GATE EXTRA TESTS (test engineer, wip33) — autosave failure atomicity, recovery and balance signs.
// Written against the v1.36-wip33 tree. Real host + FakeStore/FlakyStore, PresCore layer (no WPF).
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.Common;
using Alabed.Presentation.Core.Purchases;
using Alabed.Presentation.Core.Sales;
using Shouldly;
using Xunit;

public class AutosaveRobustnessExtraTests
{
    sealed class FlakyStore : IAutosaveStore
    {
        public Dictionary<string, string> Files = new();
        public int Writes;
        public List<string> Cleared = new();
        public bool ThrowOnSave;
        public Task SaveAsync(string screen, string json, CancellationToken ct = default)
        {
            Interlocked.Increment(ref Writes);
            if (ThrowOnSave) throw new IOException("disk full (simulated)");
            Files[screen] = json; return Task.CompletedTask;
        }
        public Task<string?> LoadAsync(string screen, CancellationToken ct = default) => Task.FromResult(Files.TryGetValue(screen, out var j) ? j : null);
        public void Clear(string screen) { Cleared.Add(screen); Files.Remove(screen); }
    }

    static async Task<(IHost host, SalesInvoiceViewModel vm, FlakyStore store, ProductHit hit, string file)> Setup()
    {
        var file = Path.Combine(Path.GetTempPath(), $"alabed-{Guid.NewGuid():N}.db");
        var host = AppHost.Build(file);
        await AppHost.InitializeDatabaseAsync(host.Services);
        using var s = host.Services.CreateScope();
        var cat = s.ServiceProvider.GetRequiredService<CatalogService>();
        var unit = await cat.CreateUnitAsync("قطعة");
        var p1 = await cat.CreateProductAsync("P1", "بلية", unit);
        var repo = s.ServiceProvider.GetRequiredService<ICatalogRepository>();
        var u1 = (await repo.GetProductWithUnitsAsync(p1))!.Units.First().Id;
        await TestSeed.SeedStockAsync(host.Services, p1, 1000);
        var vm = host.Services.GetRequiredService<SalesInvoiceViewModel>();
        var store = new FlakyStore();
        vm.AutosaveStore = store; vm.AutosaveDebounce = TimeSpan.FromMilliseconds(50);
        return (host, vm, store, new ProductHit(p1, u1, "بلية", "قطعة"), file);
    }
    static void Clean(string file) { foreach (var f in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(file) + "*")) try { File.Delete(f); } catch { } }
    static Task Pause() => Task.Delay(250);   // debounce is 50ms in these tests
    /// <summary>Condition polling (Main-approved hardening): wait until the condition holds, bounded.
    /// The existing assertion right after still decides pass/fail with the actual value - nothing weakened.</summary>
    static async Task Until(Func<bool> cond, int timeoutMs = 5000)
    { var sw = System.Diagnostics.Stopwatch.StartNew(); while (!cond() && sw.ElapsedMilliseconds < timeoutMs) await Task.Delay(20); }


    [Fact]
    public async Task A_failed_save_keeps_the_previous_snapshot_and_the_next_good_save_replaces_it()
    {
        var (host, vm, store, hit, file) = await Setup();
        try
        {
            vm.Lines.Add(new SalesLineViewModel(hit, [hit], Quantity.FromUnits(2), Money.FromPiastres(6500)));
            await Until(() => store.Files.ContainsKey("sales-invoice"));
            store.Files.ContainsKey("sales-invoice").ShouldBeTrue();
            var v1 = store.Files["sales-invoice"];
            System.Text.Json.JsonDocument.Parse(v1).RootElement.GetProperty("Lines")[0].GetProperty("QuantityThousandths").GetInt64().ShouldBe(2000);

            store.ThrowOnSave = true;                       // disk starts failing
            vm.Lines[0].Quantity = Quantity.FromUnits(7);
            await Until(() => store.Writes == 2);           // the failed attempt really happened: the VM must not crash
            store.Files["sales-invoice"].ShouldBe(v1);      // the previous valid snapshot is untouched

            store.ThrowOnSave = false;                      // disk recovers
            vm.ReceivedText = "5";
            await Until(() => store.Writes == 3);
            store.Files["sales-invoice"].ShouldNotBe(v1);   // a good save replaces it
            System.Text.Json.JsonDocument.Parse(store.Files["sales-invoice"]).RootElement
                .GetProperty("Lines")[0].GetProperty("QuantityThousandths").GetInt64().ShouldBe(7000);
        }
        finally { host.Dispose(); Clean(file); }
    }

    [Fact]
    public async Task Flush_failure_throws_to_the_caller_and_the_last_good_snapshot_survives()
    {
        var (host, vm, store, hit, file) = await Setup();
        try
        {
            vm.Lines.Add(new SalesLineViewModel(hit, [hit], Quantity.FromUnits(2), Money.FromPiastres(6500)));
            await Until(() => store.Writes == 1);
            var v1 = store.Files["sales-invoice"];

            vm.Lines[0].Quantity = Quantity.FromUnits(9);   // a pending change exists
            store.ThrowOnSave = true;
            await Should.ThrowAsync<Exception>(vm.FlushAutosaveAsync());   // surfaces so the shell can warn and keep the app open
            store.Files["sales-invoice"].ShouldBe(v1);      // nothing was lost or half-written
        }
        finally { host.Dispose(); Clean(file); }
    }

    [Fact]
    public async Task A_corrupt_snapshot_is_dropped_quietly_and_a_fresh_screen_opens()
    {
        var (host, vm, store, hit, file) = await Setup();
        try
        {
            vm.Lines.Add(new SalesLineViewModel(hit, [hit], Quantity.FromUnits(2), Money.FromPiastres(6500)));
            await Until(() => store.Files.ContainsKey("sales-invoice"));
            store.Files["sales-invoice"] = "{ this is not json";   // torn write / disk damage

            var vm2 = host.Services.GetRequiredService<SalesInvoiceViewModel>();
            vm2.AutosaveStore = store; vm2.AutosaveDebounce = TimeSpan.FromMilliseconds(50);
            await vm2.OfferAutosaveRestoreAsync();          // must not throw
            vm2.IsConfirmingRestore.ShouldBeFalse();        // nothing offered
            store.Files.ContainsKey("sales-invoice").ShouldBeFalse();   // the corrupt snapshot is dropped
            store.Cleared.ShouldContain("sales-invoice");
            vm2.Lines.ShouldBeEmpty();                      // a clean screen opens
        }
        finally { host.Dispose(); Clean(file); }
    }

    [Fact]
    public async Task A_bound_draft_deleted_elsewhere_still_autosaves_and_restores_its_screen_state()
    {
        var (host, vm, store, hit, file) = await Setup();
        try
        {
            vm.Lines.Add(new SalesLineViewModel(hit, [hit], Quantity.FromUnits(2), Money.FromPiastres(6500)));
            await vm.SaveDraftAsync();
            var drafts = await host.Services.GetRequiredService<ISalesInvoiceGateway>().ListDraftsAsync();
            drafts.Count.ShouldBe(1);
            var draftId = drafts[0].Id;

            using (var s = host.Services.CreateScope())     // the draft is deleted from the drafts list, behind this screen's back
                await s.ServiceProvider.GetRequiredService<SalesInvoiceService>().DeleteDraftAsync(draftId);

            vm.Lines[0].Quantity = Quantity.FromUnits(4);   // the owner keeps typing: the draft update fails...
            await Until(() => store.Files.TryGetValue("sales-invoice", out var j) && j.Contains("4000"));   // poll the new content
            store.Files.ContainsKey("sales-invoice").ShouldBeTrue();   // ...but the snapshot was still written (no loss)

            var vm2 = host.Services.GetRequiredService<SalesInvoiceViewModel>();
            vm2.AutosaveStore = store; vm2.AutosaveDebounce = TimeSpan.FromMilliseconds(50);
            await vm2.OfferAutosaveRestoreAsync();
            vm2.IsConfirmingRestore.ShouldBeTrue();
            await vm2.RestoreAutosaveCommand.ExecuteAsync(null);
            vm2.Lines.Count.ShouldBe(1);
            vm2.Lines[0].Quantity.ShouldBe(Quantity.FromUnits(4));     // the newer screen state comes back
            vm2.IsDraft.ShouldBeTrue();                                 // the banner still shows the draft identity
        }
        finally { host.Dispose(); Clean(file); }
    }

    [Fact]
    public async Task Supplier_balance_signs_owe_us_prepaid_and_settled_render_correctly()
    {
        var file = Path.Combine(Path.GetTempPath(), $"alabed-{Guid.NewGuid():N}.db");
        IHost? host = null;
        try
        {
            host = AppHost.Build(file);
            await AppHost.InitializeDatabaseAsync(host.Services);
            await host.Services.GetRequiredService<Alabed.Presentation.Core.Settings.IInventorySettings>().SetTrackingAsync(true);
            Guid prod, pu, sup, pm;
            using (var s = host.Services.CreateScope())
            {
                var cat = s.ServiceProvider.GetRequiredService<CatalogService>();
                var unit = await cat.CreateUnitAsync("قطعة");
                sup = await cat.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
                prod = await cat.CreateProductAsync("P1", "بلية", unit);
                pu = (await s.ServiceProvider.GetRequiredService<ICatalogRepository>().GetProductWithUnitsAsync(prod))!.Units.First().Id;
                pm = await cat.CreatePaymentMethodAsync("خزينة اختبار");
            }
            var vm = host.Services.GetRequiredService<PurchaseInvoiceViewModel>();
            await vm.LoadAsync();

            await vm.RefreshSupplierBalanceAsync();         // untouched supplier: settled
            vm.SupplierId.ShouldBeNull();                   // no supplier yet: empty text, no sign
            vm.BalanceText.ShouldBe("");

            vm.SupplierId = sup;
            vm.AddProduct(new ProductHit(prod, pu, "بلية", "قطعة"));
            vm.Lines[0].QuantityText = "10"; vm.Lines[0].CostText = "5";   // total 60 with shipping 10
            vm.ShippingText = "10"; vm.PaidText = "20";
            vm.SelectedMethod = vm.PaymentMethods.First(m => m.Name == "خزينة اختبار");   // premise change: used to rely on the first-in-list default
            await vm.SaveAndPostAsync();
            vm.IsError.ShouldBeFalse();

            using (var s = host.Services.CreateScope())
                (await s.ServiceProvider.GetRequiredService<PartyLedgerService>().GetBalanceAsync(sup)).ToPounds().ShouldBe(-40m);
            await vm.RefreshSupplierBalanceAsync();
            vm.BalanceText.ShouldStartWith("دائن");         // negative = we owe him (creditor)
            vm.BalanceText.ShouldContain("علينا");
            vm.BalanceText.ShouldContain("40");
            vm.BalanceText.ShouldNotContain("عليه");        // not the wrong direction

            using (var s = host.Services.CreateScope())     // pay him 80: 40 settles the debt, 40 prepaid
                await s.ServiceProvider.GetRequiredService<PaymentService>().CreateAsync(
                    DateOnly.FromDateTime(DateTime.Today), sup, PaymentDirection.Disbursement, 80m, pm, []);
            await vm.RefreshSupplierBalanceAsync();
            vm.BalanceText.ShouldStartWith("مدين");         // positive = he owes us (prepaid, debtor)
            vm.BalanceText.ShouldContain("عليه");
            vm.BalanceText.ShouldContain("40");
            vm.BalanceText.ShouldNotContain("علينا");

            using (var s = host.Services.CreateScope())     // take the prepayment back: settled
                await s.ServiceProvider.GetRequiredService<PaymentService>().CreateAsync(
                    DateOnly.FromDateTime(DateTime.Today), sup, PaymentDirection.Receipt, 40m, pm, []);
            await vm.RefreshSupplierBalanceAsync();
            vm.BalanceText.ShouldBe("متصفر");               // wip34 wording for a settled account
        }
        finally { host?.Dispose(); Clean(file); }
    }
}
