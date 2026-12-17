using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Alabed.Infrastructure.Persistence;
using Alabed.Presentation.Core.Sales;
using Alabed.Presentation.Core.StockCount;
using Shouldly;
using Xunit;

/// <summary>Real-host (SQLite, production gateway): a surplus the backend cannot cost is never stored without a typed cost, and the screen asks for it.</summary>
public class StockCountSurplusCostHostTests
{
    [Fact]
    public async Task Surplus_with_no_known_cost_asks_for_the_cost_then_approves_with_it_and_stores_that_cost()
    {
        var file = Path.Combine(Path.GetTempPath(), $"cnt-cost-{Guid.NewGuid():N}.db");
        var host = AppHost.Build(file); await AppHost.InitializeDatabaseAsync(host.Services);
        try
        {
            ProductHit hit; Guid product;
            using (var s = host.Services.CreateScope())
            {
                var cat = s.ServiceProvider.GetRequiredService<CatalogService>();
                await cat.CreateWarehouseAsync("الرئيسي");
                var u = await cat.CreateUnitAsync("قطعة"); product = await cat.CreateProductAsync("P7", "صنف جرد", u);
                var unit = (await s.ServiceProvider.GetRequiredService<ICatalogRepository>().GetProductWithUnitsAsync(product))!.Units.Single().Id;
                hit = new ProductHit(product, unit, "صنف جرد", "قطعة");
            }
            var vm = host.Services.GetRequiredService<StockCountViewModel>();
            await vm.LoadAsync(); vm.NewCount();
            await vm.PickAsync(hit); vm.CountText = "5"; await vm.AddCountAsync();
            vm.IsError.ShouldBeFalse(vm.Message);
            await vm.AskApproveAsync();
            // Premise change (stage 4 recipes, Dec 10): the screen now asks the backend BEFORE approving, so a
            // cost-less surplus never fails an approval the owner already gave. Nothing is approved yet.
            vm.IsApproved.ShouldBeFalse(); vm.IsAskingSurplusCost.ShouldBeTrue(); vm.IsConfirming.ShouldBeFalse();
            vm.SurplusCosts.Select(e => e.ProductId).ShouldBe([product]);
            // an empty or non-positive cost does not go through
            await vm.ConfirmSurplusCostsAsync(); vm.IsApproved.ShouldBeFalse(); vm.IsError.ShouldBeTrue(); vm.IsAskingSurplusCost.ShouldBeTrue();
            vm.SurplusCosts[0].CostText = "0"; await vm.ConfirmSurplusCostsAsync(); vm.IsApproved.ShouldBeFalse(); vm.IsAskingSurplusCost.ShouldBeTrue();
            vm.SurplusCosts[0].CostText = "12.50";
            await vm.ConfirmSurplusCostsAsync();
            vm.IsError.ShouldBeFalse(vm.Message); vm.IsApproved.ShouldBeTrue(); vm.IsAskingSurplusCost.ShouldBeFalse();
            using var s2 = host.Services.CreateScope();
            var mv = await s2.ServiceProvider.GetRequiredService<AlabedDbContext>().StockMovements.AsNoTracking().Where(m => m.ProductId == product).ToListAsync();
            mv.Count.ShouldBe(1); mv[0].UnitCost!.Value.Piastres.ShouldBe(1250);   // the typed cost is what was stored
        }
        finally { host.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); foreach (var x in new[] { file, file + "-wal", file + "-shm" }) if (File.Exists(x)) File.Delete(x); }
    }
}
