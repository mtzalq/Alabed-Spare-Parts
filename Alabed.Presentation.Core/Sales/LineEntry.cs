using Alabed.Grid;
using Alabed.Grid.Presentation;


namespace Alabed.Presentation.Core.Sales;

/// <summary>Result of parsing the quantity cell. Price and UnitName are null when not typed.</summary>
public sealed record LineEntryResult(long QuantityThousandths, long? PricePiastres, string? UnitName);

public static class LineEntry
{
    /// <summary>
    /// Parses the quantity cell: "3*100" (PO-15, via the grid lane's parser: 3 at price 100),
    /// "2علبة" or "2 علبة" (PO-40/49, quantity with unit name), or a plain number "2.5".
    /// Digits may be Arabic-Indic. Returns null when the text is not understood or the unit name is unknown.
    /// </summary>
    public static LineEntryResult? Parse(string? text, IEnumerable<string> unitNames)
    {
        var t = ArabicNormalizer.Normalize(text).Replace('\u066B', '.').Replace('\u066C', ' ');
        t = System.Text.RegularExpressions.Regex.Replace(t, @"(?<=\d),(?=\d)", ".");
        if (t.Length == 0) return null;

        if (t.Contains('*'))
            return QuickEntryParser.TryParse(t, out var q, out var p) ? new(q, p, null) : null;

        var i = 0;
        while (i < t.Length && (char.IsDigit(t[i]) || t[i] == '.')) i++;
        if (i == 0) return null;
        if (!ScaledNumber.TryParse(t[..i], 3, out var qty)) return null;
        var unit = t[i..].Trim();
        if (unit.Length == 0) return new(qty, null, null);

        var match = unitNames.FirstOrDefault(u => ArabicNormalizer.Normalize(u) == unit);
        return match is null ? null : new(qty, null, match);
    }

    /// <summary>
    /// Price typed by the user, in piastres. More than 2 decimals rounds half away from zero on entry (SAL-20 note in spec v0.3);
    /// Arabic digits and the Arabic decimal separator are accepted. Null when not a non-negative number.
    /// </summary>
    public static long? ParsePricePiastres(string? text)
    {
        var t = Alabed.Grid.InputText.Number(text);
        if (!decimal.TryParse(t, System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var d) || d < 0)
            return null;
        return (long)Math.Round(d * 100m, 0, MidpointRounding.AwayFromZero);
    }
}
