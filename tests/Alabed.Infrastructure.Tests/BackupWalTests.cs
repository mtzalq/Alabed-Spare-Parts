using Microsoft.Data.Sqlite;
using Alabed.Composition;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// T-SYS-08a risk: backup of a live SQLite file. If the app uses WAL, committed rows can sit in -wal and a plain file copy of .db misses them.
public class BackupWalTests
{
    [Fact]
    public async Task Backup_contains_committed_rows_even_when_connection_is_still_open_in_WAL_mode()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"alabed-wal-{Guid.NewGuid():N}"); Directory.CreateDirectory(dir);
        var db = Path.Combine(dir, "t.db");
        using var live = new SqliteConnection($"Data Source={db};Pooling=False"); live.Open();
        void Exec(SqliteConnection c, string sql) { using var cmd = c.CreateCommand(); cmd.CommandText = sql; cmd.ExecuteNonQuery(); }
        Exec(live, "PRAGMA journal_mode=WAL;"); Exec(live, "CREATE TABLE t(x INTEGER);");
        for (var i = 0; i < 50; i++) Exec(live, $"INSERT INTO t VALUES({i});");   // committed, probably still in -wal

        var backup = await BackupService.BackupAsync(db, Path.Combine(dir, "bak"));

        using var b = new SqliteConnection($"Data Source={backup};Pooling=False;Mode=ReadOnly"); b.Open();
        using var q = b.CreateCommand(); q.CommandText = "SELECT COUNT(*) FROM t";
        Convert.ToInt32(q.ExecuteScalar()).ShouldBe(50);
        SqliteConnection.ClearAllPools();
    }
}
