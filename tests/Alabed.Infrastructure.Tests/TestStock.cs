using Alabed.Domain.Common;
using Alabed.Domain.Entities.Stock;
using Alabed.Domain.Entities.Warehouses;
using Alabed.Infrastructure.Persistence;

namespace Alabed.Infrastructure.Tests;

/// <summary>
/// Test seed: since 2026-11-30 a product cannot be sold without stock, so tests that exercise
/// money/documents give their products a large opening balance (cost unknown, like a fresh shop) in every
/// existing warehouse, creating "المخزن الرئيسي" when none exists. Call after creating the product.
/// </summary>
internal static class TestStock
{
    public static async Task<Guid> SeedAsync(AlabedDbContext ctx, Guid productId, decimal units = 100_000m)
    {
        var repo = new CatalogRepository(ctx);
        var warehouses = await repo.ListWarehousesAsync();
        if (warehouses.Count == 0)
        {
            var uow = new UnitOfWork(ctx);
            await new Alabed.Application.Services.CatalogService(repo, uow).CreateWarehouseAsync("المخزن الرئيسي");
            warehouses = await repo.ListWarehousesAsync();
        }
        foreach (var w in warehouses)
            ctx.StockMovements.Add(new StockMovement(
                productId, w.Id, null, Quantity.FromUnits(units), null,
                StockMovementType.OpeningBalance, DocumentKind.OpeningBalance, Guid.NewGuid(),
                new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc), new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc)));
        await ctx.SaveChangesAsync();
        return warehouses[0].Id;
    }
}
