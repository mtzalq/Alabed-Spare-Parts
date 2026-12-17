using Microsoft.Data.Sqlite;

namespace Alabed.Composition;

/// <summary>
/// SYS-08: one-click backup - SQLite online backup (SqliteConnection.BackupDatabase), so
/// committed rows still sitting in the -wal file are included (T-SYS-08a risk found in
/// review: a plain file copy loses them in WAL mode). Verified by page count and
/// integrity_check. A failed backup must warn but never block closing the app (the caller
/// catches BackupFailure and shows the GEN-18 message). Messages are Arabic: the caller
/// shows ex.Message to the user.
/// Restore: verifies the backup first, takes a safety copy of the current database, writes
/// to a temp file and only then swaps it in - the current database is never overwritten
/// before the replacement is proven good.
/// </summary>
public static class BackupService
{
    public sealed class BackupFailure(string message, Exception? inner = null)
        : Exception(message, inner);

    /// <summary>Schema version of this build's database (stored in PRAGMA user_version). A backup from a newer version is refused.</summary>
    public const int CurrentSchemaVersion = Alabed.Infrastructure.Persistence.SchemaUpgrades.CurrentSchemaVersion;

    /// <summary>Tables every Alabed database has; their absence means the file is not a Alabed backup (DEF-105).</summary>
    private static readonly string[] AlabedMarkerTables =
        ["AppSettings", "Products", "Parties", "SalesInvoices", "PurchaseInvoices", "PartyPayments", "StockMovements"];

    private const string DiskFullMessage =
        "مفيش مساحة كافية على القرص لحفظ النسخة الاحتياطية. فرّغ مساحة وجرّب تاني.";

    /// <summary>Backs up the database to destDir/alabed-backup-yyyyMMdd-HHmmss.db. Returns the backup path.</summary>
    public static async Task<string> BackupAsync(string databaseFile, string destDir, CancellationToken ct = default)
    {
        if (!File.Exists(databaseFile))
            throw new BackupFailure($"Database file not found: {databaseFile}");

        try
        {
            Directory.CreateDirectory(destDir);
            // Second-resolution names collide on repeated backups; suffix until free.
            var target = Path.Combine(destDir, $"alabed-backup-{DateTime.Now:yyyyMMdd-HHmmss}.db");
            for (var n = 2; File.Exists(target); n++)
                target = Path.Combine(destDir, $"alabed-backup-{DateTime.Now:yyyyMMdd-HHmmss}-{n}.db");

            await BackupToFileAsync(databaseFile, target, ct);
            PruneOldBackups(destDir);
            return target;
        }
        catch (BackupFailure)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new BackupFailure($"مقدرتش أعمل نسخة احتياطية: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Online-backup of databaseFile into the exact target file, verified by page count and
    /// integrity_check. A failed attempt deletes the partial file.
    /// </summary>
    public static async Task BackupToFileAsync(string databaseFile, string target, CancellationToken ct = default)
    {
        try
        {
            long sourcePages;
            await using (var source = new SqliteConnection($"Data Source={databaseFile};Pooling=False;Mode=ReadOnly"))
            {
                await source.OpenAsync(ct);
                sourcePages = PageCount(source);

                await using var dest = new SqliteConnection($"Data Source={target};Pooling=False");
                await dest.OpenAsync(ct);
                source.BackupDatabase(dest);
            }

            // Verify (T-SYS-08a): the copy must hold every page of the source and pass integrity_check.
            await using (var check = new SqliteConnection($"Data Source={target};Pooling=False;Mode=ReadOnly"))
            {
                await check.OpenAsync(ct);

                var copyPages = PageCount(check);
                if (copyPages != sourcePages)
                    throw new BackupFailure($"Backup verification failed: source {sourcePages} pages, copy {copyPages} pages.");

                var integrity = await IntegrityCheckAsync(check, ct);
                if (integrity != "ok")
                    throw new BackupFailure($"Backup integrity_check failed: {integrity}");
            }
        }
        catch (BackupFailure)
        {
            TryDeletePartial(target);
            throw;
        }
        catch (Exception ex)
        {
            TryDeletePartial(target);
            throw new BackupFailure(IsDiskFull(ex) ? DiskFullMessage : $"مقدرتش أعمل نسخة احتياطية: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Restores databaseFile from a verified backup. The current database is first copied to
    /// alabed-before-restore-yyyyMMdd-HHmmss.db next to it; the swap happens only after the
    /// restored file passes integrity_check. Call with the app closed (no open connections).
    /// Returns the safety-copy path, or null when there was no current database.
    /// </summary>
    public static async Task<string?> RestoreAsync(string databaseFile, string backupFile, CancellationToken ct = default)
    {
        if (!File.Exists(backupFile))
            throw new BackupFailure($"Backup file not found: {backupFile}");

        // 1. The backup itself must be a healthy SQLite database before anything is touched,
        //    and it must be a Alabed database of a compatible schema version (DEF-105).
        long backupPages;
        await using (var check = new SqliteConnection($"Data Source={backupFile};Pooling=False;Mode=ReadOnly"))
        {
            try
            {
                await check.OpenAsync(ct);
                backupPages = PageCount(check);
                var integrity = await IntegrityCheckAsync(check, ct);
                if (integrity != "ok")
                    throw new BackupFailure("ملف النسخة الاحتياطية تالف ومينفعش يترجّع. جرّب نسخة أقدم من مجلد Backups.");

                var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                await using (var cmd = check.CreateCommand())
                {
                    cmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table'";
                    await using var reader = await cmd.ExecuteReaderAsync(ct);
                    while (await reader.ReadAsync(ct))
                        tables.Add(reader.GetString(0));
                }
                if (AlabedMarkerTables.Any(t => !tables.Contains(t)))
                    throw new BackupFailure(
                        "ملف النسخة الاحتياطية مش قاعدة بيانات العابد لقطع الغيار. اختار نسخة صحيحة من مجلد Backups.");

                await using (var cmd = check.CreateCommand())
                {
                    cmd.CommandText = "PRAGMA user_version";
                    var version = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
                    if (version > CurrentSchemaVersion)
                        throw new BackupFailure(
                            "النسخة الاحتياطية دي من إصدار أحدث من البرنامج. حدّث العابد لقطع الغيار الأول وبعدين ارجّع النسخة.");
                }
            }
            catch (SqliteException ex)
            {
                throw new BackupFailure("ملف النسخة الاحتياطية تالف ومينفعش يترجّع. جرّب نسخة أقدم من مجلد Backups.", ex);
            }
        }

        // 2. Safety copy of the current database: a raw byte copy of the file and its -wal/-shm
        //    sidecars (restore runs with the app closed, so the set is consistent). Raw copy also
        //    works when the current database is corrupted, which online backup would not.
        string? safetyCopy = null;
        if (File.Exists(databaseFile) && new FileInfo(databaseFile).Length > 0)
        {
            safetyCopy = Path.Combine(
                Path.GetDirectoryName(Path.GetFullPath(databaseFile))!,
                $"alabed-before-restore-{DateTime.Now:yyyyMMdd-HHmmss}.db");
            File.Copy(databaseFile, safetyCopy, overwrite: true);
            foreach (var sidecar in new[] { "-wal", "-shm" })
                if (File.Exists(databaseFile + sidecar))
                    File.Copy(databaseFile + sidecar, safetyCopy + sidecar, overwrite: true);
        }

        // 3. Restore into a temp file and verify; only then swap. The current file is untouched until this point.
        var temp = databaseFile + ".restore-tmp";
        try
        {
            await BackupToFileAsync(backupFile, temp, ct);

            long restoredPages;
            await using (var verify = new SqliteConnection($"Data Source={temp};Pooling=False;Mode=ReadOnly"))
            {
                await verify.OpenAsync(ct);
                restoredPages = PageCount(verify);
            }
            if (restoredPages != backupPages)
                throw new BackupFailure("Restore verification failed: restored file does not match the backup.");

            // 4. Swap. Stale -wal/-shm sidecars belong to the old file and must not survive it.
            TryDeletePartial(databaseFile + "-wal");
            TryDeletePartial(databaseFile + "-shm");
            File.Move(temp, databaseFile, overwrite: true);

            // 5. Drop pooled connections to the pre-restore file. On Linux a pooled handle
            //    keeps reading the replaced inode, so without this the app would keep seeing
            //    the OLD database after a successful restore (found by the restore-continue
            //    test: numbering continued from the old file's sequence).
            Microsoft.Data.Sqlite.SqliteConnection.ClearPool(
                new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={databaseFile}"));
        }
        catch
        {
            TryDeletePartial(temp);
            throw;
        }

        return safetyCopy;
    }

    /// <summary>Keeps only the newest 30 backups (alabed-backup-*.db, oldest deleted first). Never throws.</summary>
    public static void PruneOldBackups(string destDir, int keep = 30)
    {
        try
        {
            var backups = new DirectoryInfo(destDir)
                .GetFiles("alabed-backup-*.db")
                .OrderByDescending(f => f.Name)
                .Skip(keep);
            foreach (var old in backups)
                old.Delete();
        }
        catch
        {
            // Retention is housekeeping; a failure here must never fail a backup.
        }
    }

    /// <summary>True when the failure chain means the disk is full (win32 ERROR_DISK_FULL, ENOSPC, SQLITE_FULL incl. extended codes).</summary>
    public static bool IsDiskFull(Exception ex) =>
        ex is IOException { HResult: var hr } && (hr & 0xFFFF) == 0x70 // ERROR_DISK_FULL
        || ex is SqliteException sql && (sql.SqliteErrorCode & 0xFF) == 13 // SQLITE_FULL
        || (ex.InnerException is not null && IsDiskFull(ex.InnerException))
        || (ex is IOException io && io.Message.Contains("No space left on device", StringComparison.OrdinalIgnoreCase));

    private static void TryDeletePartial(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Best effort: a leftover partial file is less harmful than masking the real failure.
        }
    }

    private static long PageCount(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA page_count";
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    private static async Task<string> IntegrityCheckAsync(SqliteConnection connection, CancellationToken ct)
    {
        await using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA integrity_check";
        return Convert.ToString(await pragma.ExecuteScalarAsync(ct)) ?? string.Empty;
    }
}
