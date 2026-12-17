using Alabed.Composition;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>T-SYS-08a backup verify + T-SYS-09a training wipe mechanics.</summary>
public class BackupAndTrainingTests
{
    [Fact]
    public async Task Backup_copies_and_verifies_size()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"alabed-bak-{Guid.NewGuid():N}");
        var db = Path.Combine(dir, "alabed-trial.db");
        Directory.CreateDirectory(dir);
        using (var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db};Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "CREATE TABLE t(x INTEGER); INSERT INTO t VALUES(1);";
            cmd.ExecuteNonQuery();
        }

        var backup = await BackupService.BackupAsync(db, Path.Combine(dir, "backups"));

        File.Exists(backup).ShouldBeTrue();
        using (var b = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={backup};Pooling=False;Mode=ReadOnly"))
        {
            b.Open();
            using var q = b.CreateCommand();
            q.CommandText = "SELECT COUNT(*) FROM t";
            Convert.ToInt32(q.ExecuteScalar()).ShouldBe(1);
        }
        Directory.Delete(dir, recursive: true);
    }

    [Fact]
    public async Task Backup_failure_throws_without_touching_the_source()
    {
        var missing = Path.Combine(Path.GetTempPath(), $"nope-{Guid.NewGuid():N}.db");
        await Should.ThrowAsync<BackupService.BackupFailure>(() =>
            BackupService.BackupAsync(missing, Path.GetTempPath()));
    }

    [Fact]
    public void Training_wipe_deletes_db_and_sidecars_only()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"alabed-trn-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var db = Path.Combine(dir, "alabed-training.db");
        File.WriteAllBytes(db, new byte[128]);
        File.WriteAllBytes(db + "-wal", new byte[16]);
        var other = Path.Combine(dir, "alabed-trial.db");
        File.WriteAllBytes(other, new byte[64]);

        TrainingDatabase.Wipe(db);

        File.Exists(db).ShouldBeFalse();
        File.Exists(db + "-wal").ShouldBeFalse();
        File.Exists(other).ShouldBeTrue(); // settings/trial data untouched
        Directory.Delete(dir, recursive: true);
    }
}

public class TrainingWipeGuardTests
{
    [Fact]
    public void Wipe_removes_only_the_training_db_and_leaves_the_real_db_intact()
    {
        var dir = Path.Combine(Path.GetTempPath(), "alabed-wipe-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var realDb = Path.Combine(dir, "alabed-trial.db");
            var trainingDb = Path.Combine(dir, "alabed-training.db");
            foreach (var f in new[] { realDb, realDb + "-wal", realDb + "-shm",
                                      trainingDb, trainingDb + "-wal", trainingDb + "-shm" })
                File.WriteAllText(f, "data");

            TrainingDatabase.Wipe(trainingDb, realDb);

            File.Exists(trainingDb).ShouldBeFalse();
            File.Exists(trainingDb + "-wal").ShouldBeFalse();
            File.Exists(trainingDb + "-shm").ShouldBeFalse();
            File.Exists(realDb).ShouldBeTrue();
            File.Exists(realDb + "-wal").ShouldBeTrue();
            File.Exists(realDb + "-shm").ShouldBeTrue();
            File.ReadAllText(realDb).ShouldBe("data");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Wipe_refuses_when_the_path_is_the_real_database()
    {
        var dir = Path.Combine(Path.GetTempPath(), "alabed-wipe-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var realDb = Path.Combine(dir, "alabed-trial.db");
            File.WriteAllText(realDb, "data");

            // Same file through a different relative spelling must still be refused.
            var alias = Path.Combine(dir, ".", "alabed-trial.db");
            Should.Throw<InvalidOperationException>(() => TrainingDatabase.Wipe(alias, realDb));

            File.Exists(realDb).ShouldBeTrue();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
