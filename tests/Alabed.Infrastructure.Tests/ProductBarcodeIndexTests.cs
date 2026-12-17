using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Alabed.Domain.Entities.Products;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// Unique index on non-null Product.Barcode: fresh DBs get it from the model, existing
/// DBs from SchemaUpgrades; duplicates on an existing DB skip the index instead of crashing.
public class ProductBarcodeIndexTests
{
    private static async Task<(SqliteConnection Conn, AlabedDbContext Ctx)> OpenAsync()
    {
        var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        var ctx = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(conn).Options);
        await ctx.Database.EnsureCreatedAsync();
        return (conn, ctx);
    }

    [Fact]
    public async Task Duplicate_non_null_barcode_is_rejected_on_a_fresh_db()
    {
        var (conn, ctx) = await OpenAsync();
        await using var _ = conn; await using var __ = ctx;
        var unit = new Alabed.Domain.Entities.Units.Unit("قطعة");
        ctx.Units.Add(unit);
        ctx.Products.Add(new Product("P1", "صنف أ", unit.Id, "62310001"));
        await ctx.SaveChangesAsync();
        ctx.ChangeTracker.Clear();

        ctx.Products.Add(new Product("P2", "صنف ب", unit.Id, "62310001"));
        await Should.ThrowAsync<DbUpdateException>(() => ctx.SaveChangesAsync());
    }

    [Fact]
    public async Task Null_barcodes_coexist()
    {
        var (conn, ctx) = await OpenAsync();
        await using var _ = conn; await using var __ = ctx;
        var unit = new Alabed.Domain.Entities.Units.Unit("قطعة");
        ctx.Units.Add(unit);
        ctx.Products.Add(new Product("P1", "صنف أ", unit.Id));
        ctx.Products.Add(new Product("P2", "صنف ب", unit.Id));
        await ctx.SaveChangesAsync(); // no exception
        ctx.Products.Count().ShouldBe(2);
    }

    [Fact]
    public async Task Upgrade_creates_the_index_on_an_existing_db_without_it()
    {
        var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        await using var _ = conn;
        // Simulate a legacy DB: schema created without the index.
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "CREATE TABLE Products (Id TEXT PRIMARY KEY, Barcode TEXT); INSERT INTO Products VALUES ('a', '62310001'), ('b', NULL), ('c', NULL);";
            cmd.ExecuteNonQuery();
        }

        await using var ctx = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(conn).Options);
        var applied = await SchemaUpgrades.EnsureProductBarcodeUniqueIndexAsync(ctx);
        applied.ShouldBeTrue();

        using var dup = conn.CreateCommand();
        dup.CommandText = "INSERT INTO Products VALUES ('d', '62310001');";
        Should.Throw<SqliteException>(() => dup.ExecuteNonQuery());
    }

    [Fact]
    public async Task Upgrade_skips_the_index_when_legacy_duplicates_exist()
    {
        var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        await using var _ = conn;
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "CREATE TABLE Products (Id TEXT PRIMARY KEY, Barcode TEXT); INSERT INTO Products VALUES ('a', '62310001'), ('b', '62310001');";
            cmd.ExecuteNonQuery();
        }

        await using var ctx = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(conn).Options);
        var applied = await SchemaUpgrades.EnsureProductBarcodeUniqueIndexAsync(ctx);
        applied.ShouldBeFalse(); // startup survives; index deferred until duplicates are cleaned
    }
}
