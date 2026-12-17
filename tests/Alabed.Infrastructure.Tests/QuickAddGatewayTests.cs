using Microsoft.Extensions.DependencyInjection;
using Alabed.Application.Abstractions;
using Alabed.Composition;
using Alabed.Domain.Common;
using Alabed.Presentation.Core;
using Alabed.Presentation.Core.Sales;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// Real QuickAddGateway on a real SQLite file through the real AppHost (T-SAL-18a, T-SAL-34a) + training-mode switching.
public class QuickAddGatewayTests
{
    static async Task<(Microsoft.Extensions.Hosting.IHost Host, string File)> Start(bool training = false)
    {
        var f = Path.Combine(Path.GetTempPath(), $"alabed-qa-{Guid.NewGuid():N}.db");
        var host = AppHost.Build(f, training: training);
        await AppHost.InitializeDatabaseAsync(host.Services);
        return (host, f);
    }
    static void Cleanup(Microsoft.Extensions.Hosting.IHost h, string f)
    { h.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); foreach (var x in new[] { f, f + "-wal", f + "-shm" }) if (File.Exists(x)) File.Delete(x); }

    [Fact] public async Task Creates_item_with_barcode_and_price_and_it_is_searchable_by_name_and_barcode()
    {
        var (host, f) = await Start();
        try
        {
            var gw = host.Services.GetRequiredService<IQuickAddGateway>();
            var hit = await gw.CreateAsync("بلية 6204 جديدة", "6221234567890", Money.FromPiastres(12550));
            hit.DefaultPrice!.Value.Piastres.ShouldBe(12550); hit.Barcode.ShouldBe("6221234567890");

            var search = host.Services.GetRequiredService<IProductSearch>();
            (await search.SearchAsync("بليه 6204", 10)).ShouldContain(h => h.ProductId == hit.ProductId);          // tolerant name search finds it
            (await search.FindByBarcodeAsync("6221234567890"))!.ProductId.ShouldBe(hit.ProductId);                 // T-SAL-34a round trip
        }
        finally { Cleanup(host, f); }
    }

    [Fact] public async Task Base_unit_and_default_price_list_are_reused_not_duplicated()
    {
        var (host, f) = await Start();
        try
        {
            var gw = host.Services.GetRequiredService<IQuickAddGateway>();
            await gw.CreateAsync("صنف أ", null, Money.FromPiastres(100)); await Task.Delay(5);
            await gw.CreateAsync("صنف ب", null, Money.FromPiastres(200));
            using var s = host.Services.CreateScope(); var cat = s.ServiceProvider.GetRequiredService<ICatalogRepository>();
            (await cat.ListUnitsAsync()).Count(u => u.Name == "قطعة").ShouldBe(1);
            (await cat.ListPriceListsAsync()).Count(l => l.IsDefault).ShouldBe(1);
        }
        finally { Cleanup(host, f); }
    }

    [Fact] public async Task Rapid_successive_quick_adds_do_not_collide_on_the_generated_code()
    {
        var (host, f) = await Start();
        try
        {
            var gw = host.Services.GetRequiredService<IQuickAddGateway>();
            for (var i = 0; i < 30; i++) await gw.CreateAsync($"صنف سريع {i}", null, Money.FromPiastres(100 + i));
            var search = host.Services.GetRequiredService<IProductSearch>();
            (await search.SearchAsync("سريع", 100)).Count.ShouldBe(30);
        }
        finally { Cleanup(host, f); }
    }

    [Fact] public async Task Same_barcode_twice_never_creates_two_items_with_that_barcode()
    {
        var (host, f) = await Start();
        try
        {
            var gw = host.Services.GetRequiredService<IQuickAddGateway>();
            var first = await gw.CreateAsync("أول", "777", Money.FromPiastres(100)); await Task.Delay(5);
            ProductHit? second = null;
            try { second = await gw.CreateAsync("تاني", "777", Money.FromPiastres(100)); } catch (Exception) { /* refusing is acceptable */ }
            if (second is not null) second.ProductId.ShouldBe(first.ProductId);   // or returning the existing item is acceptable
            using var s = host.Services.CreateScope();
            var all = await s.ServiceProvider.GetRequiredService<ICatalogRepository>().ListProductsAsync();
            all.Count(p => p.Barcode == "777").ShouldBe(1);
        }
        finally { Cleanup(host, f); }
    }

    [Fact] public async Task Training_flag_flows_from_AppMode_to_shell_and_sales_view_model()
    {
        var (host, f) = await Start(training: true);
        try
        {
            host.Services.GetRequiredService<AppMode>().IsTraining.ShouldBeTrue();
            host.Services.GetRequiredService<ShellViewModel>().IsTrainingMode.ShouldBeTrue();
            host.Services.GetRequiredService<SalesInvoiceViewModel>().IsTrainingMode.ShouldBeTrue();
        }
        finally { Cleanup(host, f); }
    }

    [Fact] public async Task Real_mode_has_no_training_flag()
    {
        var (host, f) = await Start(training: false);
        try { host.Services.GetRequiredService<ShellViewModel>().IsTrainingMode.ShouldBeFalse(); }
        finally { Cleanup(host, f); }
    }
}
