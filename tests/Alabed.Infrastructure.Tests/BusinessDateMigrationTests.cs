using Microsoft.EntityFrameworkCore;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;
namespace Alabed.Infrastructure.Tests;
public class BusinessDateMigrationTests
{
    [Fact]
    public async Task Real_pre17_shape_backfills_originals_only_leaves_orphans_and_reversals_null_and_is_idempotent()
    {
        using var conn=new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");await conn.OpenAsync();
        await using var c=new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(conn).Options);
        // Deliberately no EnsureCreated: all five new columns are absent in the legacy shape.
        await c.Database.ExecuteSqlRawAsync("CREATE TABLE StockMovements(Id TEXT PRIMARY KEY, SourceDocId TEXT, SourceDocType INTEGER, MovementType INTEGER)");
        foreach(var table in new[]{"SalesInvoices","PurchaseInvoices","SalesReturns","PurchaseReturns","StockCountSessions","StockTransfers"})
            await c.Database.ExecuteSqlRawAsync($"CREATE TABLE {table}(Id TEXT PRIMARY KEY, Date TEXT, UpdatedAt TEXT NULL)");
        foreach(var source in new[]{("SalesInvoices",1,3),("PurchaseInvoices",2,1),("SalesReturns",3,4),("PurchaseReturns",4,5),("StockCountSessions",6,7),("StockTransfers",10,8)})
        {
            var doc=Guid.NewGuid();var movement=Guid.NewGuid();
            await c.Database.ExecuteSqlRawAsync($"INSERT INTO {source.Item1}(Id,Date) VALUES ({{0}},'2026-11-27')",doc);
            await c.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO StockMovements VALUES({movement},{doc},{source.Item2},{source.Item3})");
        }
        var invoice=Guid.NewGuid();var reversal=Guid.NewGuid();var orphan=Guid.NewGuid();var unknown=Guid.NewGuid();
        await c.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO SalesInvoices(Id,Date) VALUES({invoice},'2026-11-25')");
        await c.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO StockMovements VALUES({reversal},{invoice},1,4)");
        await c.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO StockMovements VALUES({orphan},{unknown},1,3)");
        var edited=Guid.NewGuid();var editedMovement=Guid.NewGuid();
        await c.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO SalesInvoices(Id,Date,UpdatedAt) VALUES({edited},'2026-11-28','2026-11-29T10:00:00')");
        await c.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO StockMovements VALUES({editedMovement},{edited},1,3)");
        await SchemaUpgrades.EnsureBusinessDatesAsync(c);
        (await c.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM StockMovements WHERE BusinessDate='2026-11-27'").SingleAsync()).ShouldBe(6);
        (await c.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM StockMovements WHERE BusinessDate IS NULL").SingleAsync()).ShouldBe(2);
        (await c.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM StockMovements WHERE BusinessDate='2026-11-28'").SingleAsync()).ShouldBe(1);
        (await c.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM SalesInvoices WHERE VoidBusinessDate IS NOT NULL").SingleAsync()).ShouldBe(0);
        await c.Database.ExecuteSqlRawAsync("UPDATE StockMovements SET BusinessDate='2026-11-20' WHERE BusinessDate IS NOT NULL");
        await SchemaUpgrades.EnsureBusinessDatesAsync(c);
        (await c.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM StockMovements WHERE BusinessDate='2026-11-20'").SingleAsync()).ShouldBe(7);
        (await c.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM StockMovements WHERE BusinessDate IS NULL").SingleAsync()).ShouldBe(2);
    }
}
