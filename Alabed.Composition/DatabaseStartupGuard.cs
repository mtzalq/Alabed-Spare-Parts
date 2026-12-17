using Microsoft.Data.Sqlite;

namespace Alabed.Composition;

/// <summary>
/// Startup safety net: inspects the database file before EF touches it, so a corrupted or
/// locked database produces a clear Arabic message and is NEVER overwritten or deleted.
/// Read-only probes only.
/// </summary>
public static class DatabaseStartupGuard
{
    public enum Status
    {
        /// <summary>Existing healthy database.</summary>
        Ready,
        /// <summary>No database yet (missing or empty file) - safe to create.</summary>
        NewDatabase,
        /// <summary>Not a valid/readable SQLite database. The file is left exactly as found.</summary>
        Corrupted,
        /// <summary>Another process holds the database. Retry after closing it.</summary>
        Locked,
    }

    public sealed record Result(Status Value, string? ArabicMessage)
    {
        public bool CanProceed => Value is Status.Ready or Status.NewDatabase;
    }

    public static string CorruptedMessage =>
        "قاعدة البيانات تالفة ومش قادرة تتفتح. البرنامج مش هيعدّل أو يمسح الملف ده أبدًا. " +
        "رجّع آخر نسخة احتياطية سليمة من مجلد Backups، أو كلم " + Alabed.Presentation.Core.Setup.SupportContact.Name + " لو المشكلة فضلت.";

    public const string LockedMessage =
        "قاعدة البيانات مقفولة - غالبًا مفتوحة في برنامج تاني أو نسخة من العابد لقطع الغيار لسه شغالة. " +
        "اقفل أي نسخة تانية وجرّب تاني.";

    private static readonly byte[] SqliteHeader = "SQLite format 3\0"u8.ToArray();

    public static async Task<Result> InspectAsync(string databaseFile, CancellationToken ct = default)
    {
        if (!File.Exists(databaseFile) || new FileInfo(databaseFile).Length == 0)
            return new Result(Status.NewDatabase, null);

        // 1. Header check: a file that is not SQLite at all must never be "created into".
        var header = new byte[16];
        await using (var fs = new FileStream(databaseFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            var read = await fs.ReadAsync(header, ct);
            if (read < 16 || !header.AsSpan().SequenceEqual(SqliteHeader))
                return new Result(Status.Corrupted, CorruptedMessage);
        }

        // 2. Live probe: open read-only and run integrity_check.
        try
        {
            await using var conn = new SqliteConnection(
                $"Data Source={databaseFile};Pooling=False;Mode=ReadOnly;Default Timeout=2");
            await conn.OpenAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA integrity_check";
            var result = Convert.ToString(await cmd.ExecuteScalarAsync(ct));
            if (result != "ok")
                return new Result(Status.Corrupted, CorruptedMessage);
            return new Result(Status.Ready, null);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode is 5 or 6) // SQLITE_BUSY / SQLITE_LOCKED
        {
            return new Result(Status.Locked, LockedMessage);
        }
        catch (SqliteException)
        {
            // e.g. "file is not a database" (26) or "database disk image is malformed" (11)
            return new Result(Status.Corrupted, CorruptedMessage);
        }
    }
}
