namespace Alabed.Composition;

/// <summary>
/// SYS-09: training mode reuses the trial seeder against a SEPARATE database file.
/// Wiping training data = deleting that file (and SQLite sidecars); settings live in the
/// trial DB and are untouched. The UI shows the "بيانات تدريب" banner while the active
/// connection points at the training file.
/// </summary>
public static class TrainingDatabase
{
    public static string DefaultPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Alabed", "alabed-training.db");

    /// <summary>
    /// Deletes the training database file and its -wal/-shm sidecars. Missing files are fine.
    /// Refuses when the target is the real database (same normalized path as
    /// <paramref name="realDatabasePath"/>) so a wiring mistake can never wipe trial data.
    /// </summary>
    public static void Wipe(string? path = null, string? realDatabasePath = null)
    {
        var db = path ?? DefaultPath;
        var real = realDatabasePath ?? AppHost.DefaultDatabasePath;

        if (PathsEqual(db, real))
            throw new InvalidOperationException(
                "Refusing to wipe: the training database path is the real database path.");

        foreach (var file in new[] { db, db + "-wal", db + "-shm" })
            if (File.Exists(file))
                File.Delete(file);
    }

    private static bool PathsEqual(string a, string b) =>
        string.Equals(
            Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar),
            Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);
}
