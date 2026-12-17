using Microsoft.EntityFrameworkCore;
using Alabed.Domain.Entities.Warehouses;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>PO-65/66: the trial seeder uses the explicit main warehouse, creates one only when none exists, and never adds one to supply a default.</summary>
public class SeederWarehouseMainTests
{
    private static string[] Names() =>
        File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "sample-items.txt")).Skip(1).Take(40).ToArray();

    private static async Task<(Microsoft.Data.Sqlite.SqliteConnection, AlabedDbContext)> NewDb()
    {
        var conn = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        var ctx = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(conn).Options);
        await ctx.Database.EnsureCreatedAsync();
        return (conn, ctx);
    }

    [Fact]
    public async Task With_no_warehouse_one_is_created_and_it_is_main()
    {
        var (conn, ctx) = await NewDb(); await using var _ = conn;
        (await AlabedDbSeeder.SeedTrialAsync(ctx, Names(), new DateOnly(2026, 11, 27))).ShouldBeTrue();
        var all = await ctx.Warehouses.AsNoTracking().ToListAsync();
        all.Count.ShouldBe(1); all[0].IsMain.ShouldBeTrue();
    }

    [Fact]
    public async Task With_an_active_main_the_seeder_uses_it_and_adds_no_warehouse()
    {
        var (conn, ctx) = await NewDb(); await using var _ = conn;
        var a = new Warehouse("ب-فرع"); var main = new Warehouse("ج-رئيسي"); main.MarkMain();
        ctx.Warehouses.AddRange(a, main); await ctx.SaveChangesAsync();
        (await AlabedDbSeeder.SeedTrialAsync(ctx, Names(), new DateOnly(2026, 11, 27))).ShouldBeTrue();
        (await ctx.Warehouses.CountAsync()).ShouldBe(2);
        var used = await ctx.StockMovements.Select(m => m.WarehouseId).Distinct().ToListAsync();
        used.ShouldBe([main.Id], "the explicit main, not the first by name");
    }

    [Fact]
    public async Task With_warehouses_but_no_main_nothing_is_seeded_and_no_warehouse_is_added()
    {
        var (conn, ctx) = await NewDb(); await using var _ = conn;
        ctx.Warehouses.AddRange(new Warehouse("أ"), new Warehouse("ب")); await ctx.SaveChangesAsync();
        (await AlabedDbSeeder.SeedTrialAsync(ctx, Names(), new DateOnly(2026, 11, 27))).ShouldBeFalse();
        (await ctx.Warehouses.CountAsync()).ShouldBe(2);
        (await ctx.Warehouses.CountAsync(w => w.IsMain)).ShouldBe(0);
        (await ctx.Products.CountAsync()).ShouldBe(0);
        (await ctx.StockMovements.CountAsync()).ShouldBe(0);
        (await ctx.AppSettings.CountAsync()).ShouldBe(0, "untouched");
    }
}
