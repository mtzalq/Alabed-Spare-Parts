namespace Alabed.Grid;

/// <summary>
/// PO-26 helpers: formatting and parsing of integer minor units (piastres for money,
/// thousandths for quantities) using integer arithmetic only. No decimal, no double.
/// </summary>
public static class ScaledNumber
{
    /// <summary>
    /// Format integer minor units with thousands separators. Money keeps all scale
    /// digits (1,234.50); quantity trims trailing zeros (6 not 6.000; 2.5 not 2.500).
    /// </summary>
    public static string Format(long minorUnits, int scale, bool trimTrailingZeros)
    {
        var negative = minorUnits < 0;
        var abs = Math.Abs(minorUnits);
        var divisor = Pow10(scale);
        var whole = scale == 0 ? abs : abs / divisor;
        var fraction = scale == 0 ? 0 : abs % divisor;

        var wholeText = whole.ToString("#,##0", System.Globalization.CultureInfo.InvariantCulture);
        if (scale == 0)
        {
            return (negative ? "-" : "") + wholeText;
        }

        var fractionText = fraction.ToString().PadLeft(scale, '0');
        if (trimTrailingZeros)
        {
            fractionText = fractionText.TrimEnd('0');
        }

        return (negative ? "-" : "") + wholeText + (fractionText.Length > 0 ? "." + fractionText : "");
    }

    /// <summary>
    /// Format integer minor units as a plain invariant number for CSV/clipboard:
    /// no thousands separators, dot decimal separator, so Excel parses it as a number
    /// regardless of the machine's locale.
    /// </summary>
    public static string FormatPlain(long minorUnits, int scale, bool trimTrailingZeros)
    {
        var negative = minorUnits < 0;
        var abs = Math.Abs(minorUnits);
        var divisor = Pow10(scale);
        var whole = scale == 0 ? abs : abs / divisor;
        var fraction = scale == 0 ? 0 : abs % divisor;
        if (scale == 0)
        {
            return (negative ? "-" : "") + whole;
        }

        var fractionText = fraction.ToString().PadLeft(scale, '0');
        if (trimTrailingZeros)
        {
            fractionText = fractionText.TrimEnd('0');
        }

        return (negative ? "-" : "") + whole + (fractionText.Length > 0 ? "." + fractionText : "");
    }

    /// <summary>
    /// Parse user text ("3", "2.5", "99.99") into integer minor units at the given
    /// scale. Rejects more fraction digits than the scale and any non-numeric input.
    /// </summary>
    public static bool TryParse(string? text, int scale, out long minorUnits)
    {
        minorUnits = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var t = InputText.Number(text);
        var negative = t.StartsWith('-');
        if (negative || t.StartsWith('+'))
        {
            t = t[1..];
        }

        var parts = t.Split('.');
        if (parts.Length > 2
            || !long.TryParse(parts[0], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var whole)
            || (parts.Length == 2 && (parts[1].Length == 0 || parts[1].Length > scale || !long.TryParse(parts[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _))))
        {
            return false;
        }

        if (whole > (long.MaxValue / 2) / Pow10(scale))
        {
            return false;   // far beyond any real amount; refuse instead of wrapping around
        }

        var fraction = 0L;
        if (parts.Length == 2)
        {
            fraction = long.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) * Pow10(scale - parts[1].Length);
        }

        minorUnits = (whole * Pow10(scale) + fraction) * (negative ? -1 : 1);
        return true;
    }

    private static long Pow10(int exponent)
    {
        var result = 1L;
        for (var i = 0; i < exponent; i++)
        {
            result *= 10;
        }

        return result;
    }
}
