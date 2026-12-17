using System.Globalization;
using System.Text;

namespace Alabed.Presentation.Core.Common;

/// <summary>
/// The ONE date and time format of the app (UX rule: dates are sensitive). Every screen, export and print uses these.
/// Dates show as dd/MM/yyyy, times on a 12-hour clock with ص/م (2:30 م), always Latin digits (owner decision, Nov 29). The database keeps ISO dates; this is display only.
/// </summary>
public static class AppFormat
{
    public const string DatePattern = "dd/MM/yyyy";
    public const string TimePattern = "h:mm";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly CultureInfo Ar = CultureInfo.GetCultureInfo("ar-EG");

    public static string Date(DateOnly d) => d.ToString(DatePattern, Inv);
    public static string Date(DateTime d) => d.ToString(DatePattern, Inv);
    public static bool TryParseDate(string? text, out DateOnly date) => DateOnly.TryParseExact(LatinDigits(text).Trim(), DatePattern, Inv, DateTimeStyles.None, out date);
    /// <summary>"2:30 م": 12-hour clock for a picked time of day.</summary>
    public static string Time(TimeOnly t) => $"{t.ToString(TimePattern, Inv)} {(t.Hour < 12 ? "ص" : "م")}".Replace("00:", "12:");
    /// <summary>Reads "2:30 م" / "2:30 ص" (Latin or Arabic-Indic digits). 12 ص is midnight, 12 م is noon.</summary>
    public static bool TryParseTime(string? text, out TimeOnly time)
    {
        time = default;
        var m = System.Text.RegularExpressions.Regex.Match(LatinDigits(text).Trim(), @"^(\d{1,2}):(\d{2})\s*(ص|م)$");
        if (!m.Success) return false;
        int h = int.Parse(m.Groups[1].Value, Inv), mi = int.Parse(m.Groups[2].Value, Inv);
        if (h is < 1 or > 12 || mi > 59) return false;
        var pm = m.Groups[3].Value == "م";
        time = new TimeOnly(h % 12 + (pm ? 12 : 0), mi);
        return true;
    }
    public static string Time(DateTime d) => $"{d.ToString(TimePattern, Inv)} {(d.Hour < 12 ? "ص" : "م")}";
    /// <summary>Time for a file name, 12-hour like everywhere else (owner decision, Nov 29): "2-30 م". No ":" because Windows forbids it.</summary>
    public static string TimeForFileName(DateTime d) => $"{d.ToString("h-mm", Inv)} {(d.Hour < 12 ? "ص" : "م")}";
    public static string DateTime_(DateTime d) => $"{Date(d)} {Time(d)}";

    /// <summary>Weekday name in Arabic, Latin digits not involved.</summary>
    public static string DayName(DateTime d) => d.ToString("dddd", Ar);

    /// <summary>"الأحد 29/11/2026 14:30" for the header of printed and exported documents.</summary>
    public static string Stamp(DateTime d) => $"{DayName(d)} {Date(d)} {Time(d)}";

    /// <summary>Forces Latin digits (Arabic-Indic and Persian digits become 0-9) in any text.</summary>
    public static string LatinDigits(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
            sb.Append(c is >= '\u0660' and <= '\u0669' ? (char)('0' + (c - '\u0660')) : c is >= '\u06F0' and <= '\u06F9' ? (char)('0' + (c - '\u06F0')) : c);
        return sb.ToString();
    }
}

/// <summary>
/// Default folders and descriptive Arabic file names for exports: {app folder}\{kind}\"{title} {yyyy-MM-dd h-mm ص/م}.{ext}" (Documents\العابد لقطع الغيار only if the app folder is read-only).
/// Latin digits, no characters Windows refuses. The folder is created when asked for.
/// </summary>
public static class ExportLocations
{
    public const string RootName = "العابد لقطع الغيار";
    public static string KindFolder(ExportKind kind) => kind switch
    {
        ExportKind.Reports => "تقارير",
        ExportKind.Items => "الأصناف",
        ExportKind.Invoices => "فواتير",
        ExportKind.Statements => "كشوف حساب",
        ExportKind.Stocktake => "جرد",
        _ => "تصدير"
    };

    public static string FileName(string title, DateTime stamp, string extension)
    {
        var name = AppFormat.LatinDigits(title);
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '-');
        name = name.Replace('/', '-').Replace(':', '-').Trim().TrimEnd('.');
        if (name.Length == 0) name = "تقرير";
        if (name.Length > 90) name = name[..90].TrimEnd();
        return $"{name} {stamp.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)} {AppFormat.TimeForFileName(stamp)}.{extension.TrimStart('.')}";
    }

    /// <summary>
    /// Base folder for exports: the program's own folder (next to the exe) when it can be written to,
    /// otherwise Documents\العابد لقطع الغيار. Owner rule: exports live inside the app folder by default.
    /// </summary>
    public static string Root(string appFolder, string documentsPath)
    {
        if (!string.IsNullOrWhiteSpace(appFolder) && IsWritable(appFolder)) return appFolder;
        var docs = Path.Combine(documentsPath, RootName);
        Directory.CreateDirectory(docs);
        return docs;
    }

    public static bool IsWritable(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var probe = Path.Combine(folder, $".rw-{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probe, "x"); File.Delete(probe);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
    }

    /// <summary>{root}\{kind folder}. Creates it.</summary>
    public static string Folder(string root, ExportKind kind, bool create = true)
    {
        var dir = Path.Combine(root, KindFolder(kind));
        if (create) Directory.CreateDirectory(dir);
        return dir;
    }

    public static string DefaultPath(string root, ExportKind kind, string title, DateTime stamp, string extension)
        => Path.Combine(Folder(root, kind), FileName(title, stamp, extension));
}

public enum ExportKind { Reports, Items, Invoices, Statements, Stocktake, Other }
