namespace Alabed.Composition;

/// <summary>
/// The startup log the owner can read: one line per startup event that changes something on disk or in the
/// database (name upgrades, repairs). Lives next to the app so it is found without a console. Never throws:
/// a log that cannot be written must not stop the app from opening.
/// </summary>
public static class StartupLog
{
    public const string FileName = "startup.log";

    public static string Path(string? appFolder = null) =>
        System.IO.Path.Combine(appFolder ?? AppContext.BaseDirectory, FileName);

    public static void Write(string line, string? appFolder = null)
    {
        try
        {
            System.IO.File.AppendAllText(Path(appFolder),
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {line}{Environment.NewLine}");
        }
        catch (Exception) { /* logging is best effort; the app still opens */ }
    }
}
