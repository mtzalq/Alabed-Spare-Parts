using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Alabed.Application;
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
/// Autosave against the real stack: AppHost, real SQLite, the real FileAutosaveStore.
/// Verifies the bound draft updates in place through the production gateway, the snapshot file is
/// written atomically (no .tmp left, complete JSON), and measures the write/latency cost so the
/// "lightweight" claim is evidence, not design.
/// </summary>
public class AutosaveIntegrationTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Autosave_updates_the_bound_draft_through_the_real_gateway_and_writes_a_small_atomic_snapshot()
    {
        var f = Path.Combine(Path.GetTempPath(), $"alabed-auto-{Guid.NewGuid():N}.db");
        var dir = Path.Combine(Path.GetTempPath(), $"alabed-auto-{Guid.NewGuid():N}");
        var host = AppHost.Build(f);
        try
        {
            await AppHost.InitializeDatabaseAsync(host.Services);
            Guid product, pu;
            using (var s = host.Services.CreateScope())
            {
                var cat = s.ServiceProvider.GetRequiredService<CatalogService>();
                var unit = await cat.CreateUnitAsync("قطعة");
                await cat.CreateWarehouseAsync("الرئيسي");
                product = await cat.CreateProductAsync("P1", "بلية 30205", unit);
                await TestStock.SeedAsync(s.ServiceProvider.GetRequiredService<Persistence.AlabedDbContext>(), product);
                pu = (await s.ServiceProvider.GetRequiredService<Alabed.Application.Abstractions.ICatalogRepository>().GetProductWithUnitsAsync(product))!.Units.First().Id;
            }

            var vm = host.Services.GetRequiredService<SalesInvoiceViewModel>();
            vm.AutosaveStore.ShouldBeOfType<FileAutosaveStore>();   // the host wires the real store
            vm.AutosaveStore = new FileAutosaveStore(dir);          // redirected to a temp dir for the test

            var hit = new ProductHit(product, pu, "بلية 30205", "قطعة");
            vm.Lines.Add(new SalesLineViewModel(hit, [hit], Quantity.FromUnits(2), Money.FromPiastres(6500)));
            await vm.SaveDraftAsync();

            vm.Lines[0].Quantity = Quantity.FromUnits(5);
            var flush = Stopwatch.StartNew();
            await vm.FlushAutosaveAsync();
            flush.Stop();
            output.WriteLine($"flush (draft update on SQLite + snapshot write): {flush.ElapsedMilliseconds} ms");
            flush.ElapsedMilliseconds.ShouldBeLessThan(3000);

            // the bound draft really updated through the production gateway, same identity
            var gw = host.Services.GetRequiredService<ISalesInvoiceGateway>();
            var drafts = await gw.ListDraftsAsync();
            drafts.Count.ShouldBe(1);
            drafts[0].Total.Piastres.ShouldBe(5 * 6500);

            // the snapshot is one small complete JSON file; the temp file is gone (atomic replace)
            var files = Directory.GetFiles(dir);
            files.Length.ShouldBe(1);
            files[0].ShouldEndWith(".json");
            var json = await File.ReadAllTextAsync(files[0]);
            output.WriteLine($"snapshot size: {json.Length} bytes");
            json.Length.ShouldBeLessThan(4096);
            System.Text.Json.JsonDocument.Parse(json).RootElement.GetProperty("Screen").GetString().ShouldBe("sales-invoice");

            // write cost of the store itself, measured over 20 writes
            var store = new FileAutosaveStore(dir);
            var sw = Stopwatch.StartNew();
            for (var i = 0; i < 20; i++) await store.SaveAsync("sales-invoice", json);
            sw.Stop();
            output.WriteLine($"20 snapshot writes: {sw.ElapsedMilliseconds} ms total, {sw.ElapsedMilliseconds / 20.0:0.0} ms each");
            sw.ElapsedMilliseconds.ShouldBeLessThan(2000);
        }
        finally
        {
            host.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            foreach (var x in new[] { f, f + "-wal", f + "-shm" }) if (File.Exists(x)) File.Delete(x);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}
