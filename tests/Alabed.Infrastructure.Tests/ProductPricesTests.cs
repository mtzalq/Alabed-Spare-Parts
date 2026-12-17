using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>
/// Item card extras: Product.DefaultPurchaseCost (nullable, piastres) and the one-go named sale
/// prices API (per price list per unit).
/// </summary>
public class ProductPricesTests
{
    [Fact]
    public async Task Purchase_cost_round_trips_through_create_and_update()
    {
        await using var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        var ctx = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(conn).Options);
        ctx.Database.EnsureCreated();
        ICatalogRepository cat = new CatalogRepository(ctx);
        var svc = new CatalogService(cat, new UnitOfWork(ctx));
        var unit = await svc.CreateUnitAsync("قطعة");

        var id = await svc.CreateProductAsync("بلية", null, null, null, [],
            [new CatalogService.ProductUnitInput(unit, 1m)], null, null, purchaseCost: 12.50m);
        (await cat.GetProductAsync(id))!.DefaultPurchaseCost!.Value.Piastres.ShouldBe(1250);

        await svc.UpdateProductAsync(id, "بلية", null, null, [], null, null, purchaseCost: 15m);
        (await cat.GetProductAsync(id))!.DefaultPurchaseCost!.Value.Piastres.ShouldBe(1500);

        // Update without the cost leaves it untouched; clearing removes it; clearing with a value is refused.
        await svc.UpdateProductAsync(id, "بلية جديدة", null, null, [], null, null);
        (await cat.GetProductAsync(id))!.DefaultPurchaseCost!.Value.Piastres.ShouldBe(1500);
        await svc.UpdateProductAsync(id, "بلية", null, null, [], null, null, clearPurchaseCost: true);
        (await cat.GetProductAsync(id))!.DefaultPurchaseCost.ShouldBeNull();
        (await Should.ThrowAsync<DomainException>(() =>
            svc.UpdateProductAsync(id, "بلية", null, null, [], null, null, purchaseCost: 5m, clearPurchaseCost: true)))
            .Message.ShouldContain("مش الاتنين");
        (await Should.ThrowAsync<DomainException>(() =>
            svc.UpdateProductAsync(id, "بلية", null, null, [], null, null, purchaseCost: -1m)))
            .Message.ShouldContain("تكلفة الشراء");
    }

    [Fact]
    public async Task Named_prices_set_and_list_in_one_go_per_unit_per_list()
    {
        await using var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        var ctx = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(conn).Options);
        ctx.Database.EnsureCreated();
        ICatalogRepository cat = new CatalogRepository(ctx);
        var svc = new CatalogService(cat, new UnitOfWork(ctx));
        var piece = await svc.CreateUnitAsync("قطعة");
        var carton = await svc.CreateUnitAsync("كرتونة");
        var retail = await svc.CreatePriceListAsync("قطاعي", isDefault: true);
        var wholesale = await svc.CreatePriceListAsync("جملة");

        var id = await svc.CreateProductAsync("بلية", null, null, null, [],
            [new CatalogService.ProductUnitInput(piece, 1m), new CatalogService.ProductUnitInput(carton, 12m)],
            null, null);
        var units = (await cat.GetProductWithUnitsAsync(id))!.Units;
        var pieceRow = units.Single(u => u.UnitId == piece).Id;
        var cartonRow = units.Single(u => u.UnitId == carton).Id;

        await svc.SetProductPricesAsync(id,
        [
            new CatalogService.SetProductPriceInput(pieceRow, retail, 10m),
            new CatalogService.SetProductPriceInput(pieceRow, wholesale, 9m),
            new CatalogService.SetProductPriceInput(cartonRow, retail, 115m),
        ]);

        var rows = await svc.GetProductPricesAsync(id);
        rows.Count.ShouldBe(3);
        rows.Single(r => r.ProductUnitId == pieceRow && r.PriceListId == retail).SalePrice.ShouldBe(10m);
        rows.Single(r => r.ProductUnitId == cartonRow && r.PriceListId == retail).UnitName.ShouldBe("كرتونة");

        // Upsert + remove in one call.
        await svc.SetProductPricesAsync(id,
        [
            new CatalogService.SetProductPriceInput(pieceRow, wholesale, 8.5m),
            new CatalogService.SetProductPriceInput(cartonRow, retail, null),
        ]);
        rows = await svc.GetProductPricesAsync(id);
        rows.Count.ShouldBe(2);
        rows.Single(r => r.PriceListId == wholesale).SalePrice.ShouldBe(8.5m);

        // A unit of another product is refused; nothing is written.
        var other = await svc.CreateProductAsync("فلتر", null, null, null, [],
            [new CatalogService.ProductUnitInput(piece, 1m)], null, null);
        var otherRow = (await cat.GetProductWithUnitsAsync(other))!.Units.Single().Id;
        (await Should.ThrowAsync<DomainException>(() => svc.SetProductPricesAsync(id,
            [new CatalogService.SetProductPriceInput(pieceRow, retail, 99m),
             new CatalogService.SetProductPriceInput(otherRow, retail, 5m)])))
            .Message.ShouldContain("لا تنتمي");
        (await svc.GetProductPricesAsync(id)).Single(r => r.ProductUnitId == pieceRow && r.PriceListId == retail)
            .SalePrice.ShouldBe(10m);
    }

    [Fact]
    public async Task V14_database_upgrades_to_v13_with_null_purchase_cost()
    {
        await using var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        var script = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Assets", "schema-v1.4.sql"));
        await using (var cmd = conn.CreateCommand()) { cmd.CommandText = script; await cmd.ExecuteNonQueryAsync(); }
        await using var ctx = new AlabedDbContext(
            new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(conn).Options);
        (await SchemaUpgrades.UpgradeToCurrentAsync(ctx)).ShouldBe(SchemaUpgrades.CurrentSchemaVersion);
        SchemaUpgrades.CurrentSchemaVersion.ShouldBeGreaterThanOrEqualTo(13);
        (await ctx.Products.ToListAsync()).ShouldAllBe(p => p.DefaultPurchaseCost == null);
    }
}
