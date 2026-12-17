using Microsoft.EntityFrameworkCore;
using Alabed.Domain.Common;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

/// Seed design: seeded RNG => deterministic; dates are offsets from first launch, money is integer piastres.
public class SeederDeterminismTests
{
    static string[] Names() => File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "sample-items.txt")).Skip(1).ToArray();

    static async Task<(long SalesTotal, long PriceSum, int Invoices, DateOnly MinDate, DateOnly MaxDate)> Seed(DateOnly launch)
    {
        var conn = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:"); await conn.OpenAsync();
        await using var _ = conn;
        var ctx = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(conn).Options);
        await ctx.Database.EnsureCreatedAsync();
        (await AlabedDbSeeder.SeedTrialAsync(ctx, Names(), launch)).ShouldBeTrue();
        var inv = await ctx.SalesInvoices.ToListAsync();
        var prices = await ctx.ProductUnitPrices.ToListAsync();
        return (inv.Sum(i => i.Total.Piastres), prices.Sum(p => p.SalePrice.Piastres), inv.Count, inv.Min(i => i.Date), inv.Max(i => i.Date));
    }

    [Fact] public async Task Same_launch_day_gives_identical_data()
        => (await Seed(new DateOnly(2026, 11, 27))).ShouldBe(await Seed(new DateOnly(2026, 11, 27)));

    [Fact] public async Task Different_launch_day_shifts_dates_but_not_amounts()
    {
        var a = await Seed(new DateOnly(2026, 11, 27)); var b = await Seed(new DateOnly(2026, 12, 20));
        (a.SalesTotal, a.PriceSum, a.Invoices).ShouldBe((b.SalesTotal, b.PriceSum, b.Invoices));
        b.MaxDate.ShouldBeLessThanOrEqualTo(new DateOnly(2026, 12, 20));
        b.MinDate.ShouldBeGreaterThanOrEqualTo(new DateOnly(2026, 12, 20).AddDays(-31));
    }
}
