using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.Common;
using Alabed.Presentation.Core.Sales;
using Shouldly;
using Xunit;
using Xunit.Abstractions;

namespace Alabed.Infrastructure.Tests;

/// <summary>
/// Autosave crash-safety on the real FileAutosaveStore: a crashed mid-write never tears the previous
/// snapshot, a failed write leaves it readable, and the flush cost/write volume of a representative
/// full invoice is measured so "lightweight" is evidence.
/// </summary>
public class AutosaveCrashSafetyTests(ITestOutputHelper output)
{
    [Fact]
    public async Task A_crashed_write_never_tears_the_previous_snapshot()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"alabed-auto-{Guid.NewGuid():N}");
        try
        {
            var store = new FileAutosaveStore(dir);
            await store.SaveAsync("sales-invoice", "{\"Screen\":\"sales-invoice\",\"v\":1}");

            // a crash mid-write: a half-written temp file left behind, the real file untouched
            await File.WriteAllTextAsync(Path.Combine(dir, "sales-invoice.json.tmp"), "{\"Screen\":\"sal");
            (await store.LoadAsync("sales-invoice")).ShouldBe("{\"Screen\":\"sales-invoice\",\"v\":1}");   // the good one loads

            await store.SaveAsync("sales-invoice", "{\"Screen\":\"sales-invoice\",\"v\":2}");            // the next write recovers cleanly
            (await store.LoadAsync("sales-invoice")).ShouldContain("\"v\":2");
            Directory.GetFiles(dir, "*.tmp").Length.ShouldBe(0);

            store.Clear("sales-invoice");
            (await store.LoadAsync("sales-invoice")).ShouldBeNull();
            Directory.GetFiles(dir).Length.ShouldBe(0);                                     // clear removes the temp leftover too
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task A_failed_write_leaves_the_previous_snapshot_readable()
    {
        if (!OperatingSystem.IsLinux()) return;   // the read-only-dir trick is Unix-specific
        var dir = Path.Combine(Path.GetTempPath(), $"alabed-auto-{Guid.NewGuid():N}");
        try
        {
            var store = new FileAutosaveStore(dir);
            await store.SaveAsync("sales-invoice", "{\"Screen\":\"sales-invoice\",\"v\":1}");
            File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserExecute);   // writes now fail
            await Assert.ThrowsAnyAsync<Exception>(() => store.SaveAsync("sales-invoice", "{\"v\":2}"));
            File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            (await store.LoadAsync("sales-invoice")).ShouldBe("{\"Screen\":\"sales-invoice\",\"v\":1}");   // prior good snapshot intact
        }
        finally
        {
            try { File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); } catch { }
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task Representative_flush_cost_and_write_volume_on_a_full_invoice()
    {
        var f = Path.Combine(Path.GetTempPath(), $"alabed-auto-{Guid.NewGuid():N}.db");
        var dir = Path.Combine(Path.GetTempPath(), $"alabed-auto-{Guid.NewGuid():N}");
        var host = AppHost.Build(f);
        try
        {
            await AppHost.InitializeDatabaseAsync(host.Services);
            var hits = new List<ProductHit>();
            using (var s = host.Services.CreateScope())
            {
                var cat = s.ServiceProvider.GetRequiredService<CatalogService>();
                var unit = await cat.CreateUnitAsync("قطعة");
                await cat.CreateWarehouseAsync("الرئيسي");
                var repo = s.ServiceProvider.GetRequiredService<Alabed.Application.Abstractions.ICatalogRepository>();
                for (var i = 1; i <= 20; i++)
                {
                    var p = await cat.CreateProductAsync($"P{i}", $"بلية كبيرة موديل {i} استيراد", unit);
                    await TestStock.SeedAsync(s.ServiceProvider.GetRequiredService<Persistence.AlabedDbContext>(), p);
                    var u = (await repo.GetProductWithUnitsAsync(p))!.Units.First().Id;
                    hits.Add(new ProductHit(p, u, $"بلية كبيرة موديل {i} استيراد", "قطعة"));
                }
            }

            var vm = host.Services.GetRequiredService<SalesInvoiceViewModel>();
            var counting = new CountingStore(new FileAutosaveStore(dir));
            vm.AutosaveStore = counting;

            foreach (var h in hits)   // a representative full invoice: 20 lines, discount, header text
                vm.Lines.Add(new SalesLineViewModel(h, [h], Quantity.FromUnits(3), Money.FromPiastres(7250)));
            vm.InvoiceDiscountPiastres = 5000;
            vm.ReceivedText = "400";
            vm.SearchText = "بلية";
            await vm.SaveDraftAsync();

            var times = new List<long>();
            for (var i = 0; i < 30; i++)
            {
                vm.ReceivedText = (400 + i).ToString();          // one real change per flush
                var sw = Stopwatch.StartNew();
                await vm.FlushAutosaveAsync();
                sw.Stop();
                times.Add(sw.ElapsedMilliseconds);
            }
            times.Sort();
            var json = await File.ReadAllTextAsync(Path.Combine(dir, "sales-invoice.json"));
            output.WriteLine($"representative invoice (20 lines + header): snapshot {json.Length} bytes");
            output.WriteLine($"30 flushes (draft update on SQLite + snapshot write): min {times[0]} ms, median {times[15]} ms, p95 {times[28]} ms, max {times[29]} ms");
            output.WriteLine($"writes during 30 edited flushes: {counting.Writes} (one per real change, none for unchanged state)");
            times[29].ShouldBeLessThan(5000);
            counting.Writes.ShouldBe(30);

            var before = counting.Writes;                        // a 100-keystroke session, one pause
            for (var i = 0; i < 100; i++) vm.SearchText = "بلية" + new string('x', i % 7);
            await vm.FlushAutosaveAsync();
            output.WriteLine($"100 keystrokes, one pause: {counting.Writes - before} write");
            (counting.Writes - before).ShouldBe(1);
        }
        finally
        {
            host.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            foreach (var x in new[] { f, f + "-wal", f + "-shm" }) if (File.Exists(x)) File.Delete(x);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    sealed class CountingStore(IAutosaveStore inner) : IAutosaveStore
    {
        public int Writes;
        public Task SaveAsync(string screen, string json, CancellationToken ct = default) { Interlocked.Increment(ref Writes); return inner.SaveAsync(screen, json, ct); }
        public Task<string?> LoadAsync(string screen, CancellationToken ct = default) => inner.LoadAsync(screen, ct);
        public void Clear(string screen) => inner.Clear(screen);
    }
}
