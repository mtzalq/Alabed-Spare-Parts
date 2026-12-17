namespace Alabed.Printing;

/// <summary>
/// A date, a number or a date range is a left-to-right run inside a right-to-left line. Without isolation the
/// engine lays it out backwards, so "01/11/2026 - 30/11/2026" prints end-before-start and a shopkeeper reads a
/// period that never existed. Isolate the run; leave Arabic text alone.
/// </summary>
public static class Bidi
{
    /// <summary>Left-to-right isolate. Exposed so a dynamic number (QuestPDF's page counter) can be
    /// bracketed by a caller that cannot wrap it in a single string.</summary>
    public const char Lri = '\u2066';
    /// <summary>Pop directional isolate: closes <see cref="Lri"/>.</summary>
    public const char Pdi = '\u2069';

    /// <summary>Wraps a left-to-right run (dates, times, amounts) so it keeps its own order inside an Arabic line.</summary>
    public static string Isolate(string value) => Lri + value + Pdi;

    /// <summary>True when the text holds no Arabic letters, i.e. it is a run that must keep its left-to-right order.</summary>
    public static bool IsNeutral(string value) => value.All(c => c is not (>= '\u0600' and <= '\u06FF'));

    /// <summary>Isolates the part after the first space when it carries no Arabic letters; returns the line unchanged otherwise.</summary>
    public static string IsolateTail(string line)
    {
        var split = line.IndexOf(' ');
        if (split < 0) return line;
        var tail = line[(split + 1)..];
        if (tail.Length == 0 || !IsNeutral(tail)) return line;
        return line[..(split + 1)] + Lri + tail + Pdi;
    }
}
