using Alabed.Presentation.Core.Common;

namespace Alabed.Composition;

/// <summary>
/// The raw screen-state snapshots for crash recovery, one small JSON file per invoice screen under
/// %LocalAppData%/Alabed/autosave. Every write is atomic (temp file + replace), so a crash mid-write
/// leaves the previous valid snapshot, never a torn file.
/// </summary>
public sealed class FileAutosaveStore : IAutosaveStore
{
    private readonly string dir;

    public FileAutosaveStore(string? dir = null)
    {
        this.dir = dir ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Alabed", "autosave");
        Directory.CreateDirectory(this.dir);
    }

    private string PathFor(string screen) => Path.Combine(dir, screen + ".json");

    public async Task SaveAsync(string screen, string json, CancellationToken ct = default)
    {
        var tmp = PathFor(screen) + ".tmp";
        await File.WriteAllTextAsync(tmp, json, ct);
        File.Move(tmp, PathFor(screen), true);   // atomic replace: a crash leaves the old or the new file, never half of one
    }

    public async Task<string?> LoadAsync(string screen, CancellationToken ct = default)
    {
        try
        {
            var p = PathFor(screen);
            return File.Exists(p) ? await File.ReadAllTextAsync(p, ct) : null;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    public void Clear(string screen)
    {
        try { File.Delete(PathFor(screen)); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        try { File.Delete(PathFor(screen) + ".tmp"); }   // a leftover from a crashed write goes too
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
