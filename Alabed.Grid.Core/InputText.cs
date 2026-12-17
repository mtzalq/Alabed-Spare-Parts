using System.Globalization;
using System.Text;

namespace Alabed.Grid;

/// <summary>
/// Keyboard input as Egyptian users type it: Arabic-Indic (٠١٢) and Persian digits become Latin,
/// the Arabic decimal separator (٫) and a single comma become ".", the Arabic thousands mark (٬) and spaces are dropped.
/// Dates accept "/" "-" "." and the Arabic date separator (٫ or ؍) between day, month and year.
/// </summary>
public static class InputText
{
    public static string Digits(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c is >= '\u0660' and <= '\u0669') sb.Append((char)('0' + (c - '\u0660')));
            else if (c is >= '\u06F0' and <= '\u06F9') sb.Append((char)('0' + (c - '\u06F0')));
            else sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>Number text with Latin digits and "." as the only decimal mark. Does not validate.</summary>
    public static string Number(string? text)
    {
        var t = Digits(text).Trim().Replace("\u066C", "").Replace(" ", "").Replace("\u00A0", "").Replace('\u066B', '.');
        if (t.Count(c => c == ',') == 1 && !t.Contains('.')) t = t.Replace(',', '.');
        else if (t.Contains('.')) t = t.Replace(",", "");   // "1,000.50": comma is a thousands mark
        return t;
    }

    public static bool TryParseDate(string? text, out DateOnly date)
    {
        var t = Digits(text).Trim().Replace('-', '/').Replace('.', '/').Replace('\u066B', '/').Replace('\u060D', '/').Replace('\u2215', '/');
        return DateOnly.TryParseExact(t, ["dd/MM/yyyy", "d/M/yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    /// <summary>Whole number (counts, factors). Latin or Arabic digits, no sign, no fraction.</summary>
    public static bool TryParseWhole(string? text, out long value) =>
        long.TryParse(Digits(text).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value);
}
