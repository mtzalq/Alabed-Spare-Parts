using Microsoft.Extensions.DependencyInjection;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Alabed.Presentation.Core;
using Alabed.Presentation.Core.Sales;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// Real mode starts empty (no demo data); training mode has demo data; and an empty real DB can still make a first cash sale.
public class RealModeEmptyStartTests
{
    static async Task<(Microsoft.Extensions.Hosting.IHost H, string F)> Start(bool training)
    {
        var f = Path.Combine(Path.GetTempPath(), $"alabed-empty-{Guid.NewGuid():N}.db");
        var h = AppHost.Build(f, training: training); await AppHost.InitializeDatabaseAsync(h.Services); return (h, f);
    }
    static void Cleanup(Microsoft.Extensions.Hosting.IHost h, string f)
    { h.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); foreach (var x in new[] { f, f + "-wal", f + "-shm" }) if (File.Exists(x)) File.Delete(x); }

    [Fact] public async Task Real_mode_starts_with_no_items_parties_invoices_or_demo_numbers()
    {
        var (h, f) = await Start(false);
        try
        {
            using var s = h.Services.CreateScope(); var sp = s.ServiceProvider; var cat = sp.GetRequiredService<ICatalogRepository>();
            (await cat.ListProductsAsync()).ShouldBeEmpty();
            (await cat.ListPartiesAsync()).Where(p => p.Name != "نقدي" && !p.Name.Contains("نقد")).ShouldBeEmpty();
            var rep = sp.GetRequiredService<ReportsService>();
            (await rep.GetDebtAgingAsync(DateOnly.FromDateTime(DateTime.Today))).Rows.ShouldBeEmpty();
            var dash = await sp.GetRequiredService<DashboardService>().GetAsync();
            dash.TodaySales.Piastres.ShouldBe(0); dash.CashInDrawer.Piastres.ShouldBe(0); dash.TopDebtors.ShouldBeEmpty(); dash.LowStockCount.ShouldBe(0);
        }
        finally { Cleanup(h, f); }
    }

    [Fact] public async Task Training_mode_has_demo_data_and_real_mode_file_is_a_different_empty_database()
    {
        var (t, tf) = await Start(true); var (r, rf) = await Start(false);
        try
        {
            using var s1 = t.Services.CreateScope(); using var s2 = r.Services.CreateScope();
            (await s1.ServiceProvider.GetRequiredService<ICatalogRepository>().ListProductsAsync()).Count.ShouldBeGreaterThan(1000);
            (await s2.ServiceProvider.GetRequiredService<ICatalogRepository>().ListProductsAsync()).ShouldBeEmpty();
        }
        finally { Cleanup(t, tf); Cleanup(r, rf); }
    }

    [Fact] public async Task Empty_real_database_refuses_a_sale_of_a_quick_add_item_with_no_stock_then_allows_it_once_stock_exists()
    {
        var (h, f) = await Start(false);
        try
        {
            using (var sc0 = h.Services.CreateScope())
                await sc0.ServiceProvider.GetRequiredService<CatalogService>().CreateWarehouseAsync("المخزن الرئيسي");
            var hit = await h.Services.GetRequiredService<IQuickAddGateway>().CreateAsync("بلية 6204", null, Money.FromPiastres(12000));
            var gw = h.Services.GetRequiredService<ISalesInvoiceGateway>();
            var unitId = hit.ProductUnitId;
            var id = await gw.SaveDraftAsync(new CreateSalesInvoiceInput(DateOnly.FromDateTime(DateTime.Today), null, null, null, null, null,
                [new InvoiceLineInput(hit.ProductId, unitId, 1m, 120m)]));
            var refused = await Should.ThrowAsync<Alabed.Domain.Common.DomainException>(() => gw.PostAsync(id, new PostSalesOptions()));
            refused.Message.ShouldBe("«بلية 6204» رصيده صفر، مينفعش يتباع.");
            using (var sc = h.Services.CreateScope())
                await TestStock.SeedAsync(sc.ServiceProvider.GetRequiredService<Alabed.Infrastructure.Persistence.AlabedDbContext>(), hit.ProductId, 5m);
            var res = await gw.PostAsync(id, new PostSalesOptions());
            res.Number.ShouldBe("1"); // the refused attempt consumed no number
        }
        finally { Cleanup(h, f); }
    }
}
