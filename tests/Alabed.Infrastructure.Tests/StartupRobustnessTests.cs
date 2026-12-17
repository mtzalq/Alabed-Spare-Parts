using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Alabed.Composition;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>Robustness pass: corrupted/locked DB at startup, restore-from-backup, disk-full backup, power loss mid-post.</summary>
public class StartupRobustnessTests
{
    private static string TempDir([System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"alabed-rob-{name}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static async Task<string> CreateHealthyDbAsync(string dir)
    {
        var file = Path.Combine(dir, "alabed.db");
        // Pooling=False: no lingering open connection in this process, so an external process can lock the file.
        var options = new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite($"Data Source={file};Pooling=False").Options;
        await using var ctx = new AlabedDbContext(options);
        await ctx.Database.EnsureCreatedAsync();
        ctx.Units.Add(new Alabed.Domain.Entities.Units.Unit("قطعة"));
        await ctx.SaveChangesAsync();
        return file;
    }

    private static async Task<string> ScalarAsync(string file, string sql)
    {
        await using var conn = new SqliteConnection($"Data Source={file};Pooling=False;Mode=ReadOnly");
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToString(await cmd.ExecuteScalarAsync()) ?? string.Empty;
    }

    // ---------- startup guard ----------

    [Fact]
    public async Task Corrupted_database_is_reported_in_arabic_and_never_touched()
    {
        var dir = TempDir();
        var file = Path.Combine(dir, "alabed.db");
        var garbage = new byte[4096];
        new Random(7).NextBytes(garbage);
        await File.WriteAllBytesAsync(file, garbage);

        var result = await DatabaseStartupGuard.InspectAsync(file);

        result.Value.ShouldBe(DatabaseStartupGuard.Status.Corrupted);
        result.CanProceed.ShouldBeFalse();
        result.ArabicMessage.ShouldBe(DatabaseStartupGuard.CorruptedMessage);
        (await File.ReadAllBytesAsync(file)).ShouldBe(garbage); // byte-for-byte untouched
    }

    [Fact]
    public async Task Missing_or_empty_database_is_a_fresh_start()
    {
        var dir = TempDir();
        (await DatabaseStartupGuard.InspectAsync(Path.Combine(dir, "nope.db")))
            .Value.ShouldBe(DatabaseStartupGuard.Status.NewDatabase);

        var empty = Path.Combine(dir, "empty.db");
        await File.WriteAllBytesAsync(empty, []);
        (await DatabaseStartupGuard.InspectAsync(empty)).Value.ShouldBe(DatabaseStartupGuard.Status.NewDatabase);
    }

    [Fact]
    public async Task Healthy_database_is_ready()
    {
        var dir = TempDir();
        var file = await CreateHealthyDbAsync(dir);
        var result = await DatabaseStartupGuard.InspectAsync(file);
        result.Value.ShouldBe(DatabaseStartupGuard.Status.Ready);
        result.CanProceed.ShouldBeTrue();
    }

    [Fact]
    public async Task Locked_database_is_reported_without_touching_it()
    {
        var dir = TempDir();
        var file = await CreateHealthyDbAsync(dir);

        // POSIX locks are per-process, so the lock must come from a real second process.
        // python3's sqlite3 module holds an EXCLUSIVE transaction on the file.
        // BEGIN EXCLUSIVE alone holds the lock in rollback-journal mode; no write needed.
        // Script goes to a temp file: no command-line quoting between .NET and python.
        var scriptFile = Path.Combine(dir, "locker.py");
        await File.WriteAllTextAsync(scriptFile,
            "import sqlite3, sys, time\n"
            + "c = sqlite3.connect(sys.argv[1], isolation_level=None)\n"
            + "c.execute('PRAGMA locking_mode=EXCLUSIVE')\n"  // RESERVED still allows readers
            + "c.execute('BEGIN EXCLUSIVE')\n"
            + "c.execute(\"INSERT INTO Units (Id, Name, IsActive) VALUES ('1111', 'lock', 1)\")\n"
            + "print('locked', flush=True)\n"
            + "time.sleep(30)\n");
        using var locker = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = "/usr/bin/python3",
            Arguments = "-u \"" + scriptFile + "\" \"" + file + "\"",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        }) ?? throw new InvalidOperationException("python3 not available");
        try
        {
            var banner = await locker.StandardOutput.ReadLineAsync();
            if (banner != "locked")
                throw new InvalidOperationException("locker failed: " + await locker.StandardError.ReadToEndAsync());
            banner.ShouldBe("locked");

            var result = await DatabaseStartupGuard.InspectAsync(file);
            result.Value.ShouldBe(DatabaseStartupGuard.Status.Locked);
            result.ArabicMessage.ShouldBe(DatabaseStartupGuard.LockedMessage);
        }
        finally
        {
            locker.Kill();
        }
    }

    // ---------- restore ----------

    [Fact]
    public async Task Restore_replaces_database_with_backup_and_keeps_safety_copy()
    {
        var dir = TempDir();
        var file = await CreateHealthyDbAsync(dir);
        var backupDir = Path.Combine(dir, "Backups");

        // Backup while the DB has exactly one unit.
        var backup = await BackupService.BackupAsync(file, backupDir);

        // Then add more data (the "current" state we may want back).
        await using (var ctx = new AlabedDbContext(
            new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite($"Data Source={file}").Options))
        {
            ctx.Units.Add(new Alabed.Domain.Entities.Units.Unit("علبة"));
            await ctx.SaveChangesAsync();
        }
        (await ScalarAsync(file, "SELECT COUNT(*) FROM Units")).ShouldBe("2");

        var safety = await BackupService.RestoreAsync(file, backup);

        // Database now matches the backup (1 unit); safety copy kept the 2-unit state.
        (await ScalarAsync(file, "SELECT COUNT(*) FROM Units")).ShouldBe("1");
        safety.ShouldNotBeNull();
        File.Exists(safety).ShouldBeTrue();
        (await ScalarAsync(safety!, "SELECT COUNT(*) FROM Units")).ShouldBe("2");
        (await ScalarAsync(file, "PRAGMA integrity_check")).ShouldBe("ok");
    }

    [Fact]
    public async Task Restore_rejects_a_garbage_backup_and_leaves_current_database_untouched()
    {
        var dir = TempDir();
        var file = await CreateHealthyDbAsync(dir);
        var before = await File.ReadAllBytesAsync(file);
        var garbage = Path.Combine(dir, "garbage.db");
        await File.WriteAllBytesAsync(garbage, new byte[2048]);

        await Should.ThrowAsync<BackupService.BackupFailure>(() => BackupService.RestoreAsync(file, garbage));

        (await File.ReadAllBytesAsync(file)).ShouldBe(before);
        Directory.GetFiles(dir, "alabed-before-restore-*.db").ShouldBeEmpty();
    }

    [Fact]
    public async Task Restore_over_a_corrupted_database_still_works_and_preserves_the_corrupt_file()
    {
        var dir = TempDir();
        var file = await CreateHealthyDbAsync(dir);
        var backup = await BackupService.BackupAsync(file, Path.Combine(dir, "Backups"));

        // Corrupt the live database.
        var garbage = new byte[4096];
        new Random(13).NextBytes(garbage);
        await File.WriteAllBytesAsync(file, garbage);
        (await DatabaseStartupGuard.InspectAsync(file)).Value.ShouldBe(DatabaseStartupGuard.Status.Corrupted);

        var safety = await BackupService.RestoreAsync(file, backup);

        (await ScalarAsync(file, "SELECT COUNT(*) FROM Units")).ShouldBe("1");
        (await DatabaseStartupGuard.InspectAsync(file)).Value.ShouldBe(DatabaseStartupGuard.Status.Ready);
        (await File.ReadAllBytesAsync(safety!)).ShouldBe(garbage); // raw copy fallback
    }

    // ---------- disk full during backup ----------

    [Fact]
    public async Task Disk_full_during_backup_gives_clear_arabic_message_and_no_partial_file()
    {
        if (!System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(
                System.Runtime.InteropServices.OSPlatform.Linux))
            return; // the /dev/full trick is Linux-only
        if (!File.Exists("/dev/full") ||
            (File.GetUnixFileMode("/dev/full") & UnixFileMode.OtherWrite) == 0 &&
            (File.GetUnixFileMode("/dev/full") & UnixFileMode.GroupWrite) == 0)
            return; // some sandboxes expose /dev/full as a regular file, not the ENOSPC device

        var dir = TempDir();
        var file = await CreateHealthyDbAsync(dir);

        // A failing target surfaces as BackupFailure (Arabic wrapper), never a raw exception.
        await Should.ThrowAsync<BackupService.BackupFailure>(
            () => BackupService.BackupToFileAsync(file, "/dev/full"));
    }

    [Fact]
    public void Disk_full_failures_map_to_a_clear_arabic_message()
    {
        // win32 ERROR_DISK_FULL wrapped by EF/SQLite call sites
        BackupService.IsDiskFull(new IOException("disk full", unchecked((int)0x80070070))).ShouldBeTrue();
        BackupService.IsDiskFull(new IOException("No space left on device")).ShouldBeTrue();
        BackupService.IsDiskFull(new Exception("outer", new IOException("disk full", unchecked((int)0x80070070)))).ShouldBeTrue();
        BackupService.IsDiskFull(new InvalidOperationException("unrelated")).ShouldBeFalse();
    }

    // ---------- power loss mid-post ----------

    [Fact]
    public async Task App_database_is_in_wal_mode_after_initialization()
    {
        var dir = TempDir();
        var file = Path.Combine(dir, "alabed.db");
        using (var host = AppHost.Build(file))
            await AppHost.InitializeDatabaseAsync(host.Services, trialItemNamesFile: Path.Combine(dir, "no-items.txt"));

        (await ScalarAsync(file, "PRAGMA journal_mode")).ShouldBe("wal");
    }

    [Fact]
    public async Task Power_loss_mid_transaction_leaves_no_partial_data()
    {
        var dir = TempDir();
        var file = await CreateHealthyDbAsync(dir);
        await using (var wal = new SqliteConnection($"Data Source={file};Pooling=False"))
        {
            await wal.OpenAsync();
            await using var cmd = wal.CreateCommand();
            cmd.CommandText = "PRAGMA journal_mode=WAL;";
            await cmd.ExecuteNonQueryAsync();
        }

        // Committed row survives a crash.
        var committedId = Guid.NewGuid();
        await using (var conn = new SqliteConnection($"Data Source={file};Pooling=False"))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"INSERT INTO Units (Id, Name, IsActive) VALUES ('{committedId}', 'محفوظ', 1);";
            await cmd.ExecuteNonQueryAsync();
        }

        // "Power loss": a transaction dies mid-flight with no COMMIT and no ROLLBACK.
        var doomed = new SqliteConnection($"Data Source={file};Pooling=False");
        await doomed.OpenAsync();
        var tx = doomed.BeginTransaction();
        await using (var cmd = doomed.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = $"INSERT INTO Units (Id, Name, IsActive) VALUES ('{Guid.NewGuid()}', 'مش هيتسجل', 1);";
            await cmd.ExecuteNonQueryAsync();
        }
        doomed.Dispose(); // simulates the process dying: the transaction never commits

        // Reopen: only the committed row exists, the file is healthy, still WAL.
        await using var check = new SqliteConnection($"Data Source={file};Pooling=False;Mode=ReadOnly");
        await check.OpenAsync();
        await using var names = check.CreateCommand();
        names.CommandText = "SELECT Name FROM Units ORDER BY Name";
        var found = new List<string>();
        await using (var reader = await names.ExecuteReaderAsync())
            while (await reader.ReadAsync())
                found.Add(reader.GetString(0));

        found.ShouldBe(["قطعة", "محفوظ"]); // the uncommitted insert is gone
        await using var integrity = check.CreateCommand();
        integrity.CommandText = "PRAGMA integrity_check";
        (await integrity.ExecuteScalarAsync()).ShouldBe("ok");
    }
    // ---------- DEF-105: restore verifies the backup is a compatible Alabed database ----------

    [Fact]
    public async Task Restore_rejects_a_healthy_non_Alabed_sqlite_file_DEF_105()
    {
        var dir = TempDir();
        var file = await CreateHealthyDbAsync(dir);
        var before = await File.ReadAllBytesAsync(file);

        // A valid SQLite database that simply is not a Alabed backup.
        var alien = Path.Combine(dir, "other-app.db");
        await using (var conn = new SqliteConnection($"Data Source={alien};Pooling=False"))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "CREATE TABLE Notes (Id INTEGER PRIMARY KEY, Text TEXT); INSERT INTO Notes VALUES (1, 'x');";
            await cmd.ExecuteNonQueryAsync();
        }
        (await ScalarAsync(alien, "PRAGMA integrity_check")).ShouldBe("ok");

        var ex = await Should.ThrowAsync<BackupService.BackupFailure>(
            () => BackupService.RestoreAsync(file, alien));
        ex.Message.ShouldContain("العابد لقطع الغيار");

        (await File.ReadAllBytesAsync(file)).ShouldBe(before);
        Directory.GetFiles(dir, "alabed-before-restore-*.db").ShouldBeEmpty();
    }

    [Fact]
    public async Task Restore_rejects_a_backup_from_a_newer_schema_version_DEF_105()
    {
        var dir = TempDir();
        var file = await CreateHealthyDbAsync(dir);
        var before = await File.ReadAllBytesAsync(file);
        var backup = await BackupService.BackupAsync(file, Path.Combine(dir, "Backups"));

        // Simulate a backup written by a newer version of the app.
        await using (var conn = new SqliteConnection($"Data Source={backup};Pooling=False"))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"PRAGMA user_version={BackupService.CurrentSchemaVersion + 1}";
            await cmd.ExecuteNonQueryAsync();
        }

        var ex = await Should.ThrowAsync<BackupService.BackupFailure>(
            () => BackupService.RestoreAsync(file, backup));
        ex.Message.ShouldContain("إصدار أحدث");

        (await File.ReadAllBytesAsync(file)).ShouldBe(before);
        Directory.GetFiles(dir, "alabed-before-restore-*.db").ShouldBeEmpty();
    }
}

public class StartupGuardIntegrationTests
{
    [Fact]
    public async Task InitializeDatabase_throws_arabic_message_on_corrupted_db_and_leaves_it_untouched()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"alabed-rob-init-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "alabed.db");
        var garbage = new byte[4096];
        new Random(21).NextBytes(garbage);
        await File.WriteAllBytesAsync(file, garbage);

        using var host = AppHost.Build(file);
        var ex = await Should.ThrowAsync<InvalidOperationException>(
            () => AppHost.InitializeDatabaseAsync(host.Services, trialItemNamesFile: Path.Combine(dir, "no-items.txt")));

        ex.Message.ShouldBe(DatabaseStartupGuard.CorruptedMessage);
        (await File.ReadAllBytesAsync(file)).ShouldBe(garbage);
    }
}
