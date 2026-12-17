using System.Text;

namespace Alabed.Presentation.Core.Sales;

/// <summary>
/// Tolerant Arabic search key (PO-32/33): hamza forms to alef, taa marbuta to haa, alef maqsura to yaa,
/// tashkeel and tatweel removed, Arabic-Indic digits to Latin, lowercase, whitespace collapsed.
/// Both the query and the indexed names go through the same function.
/// </summary>
public static class ArabicNormalizer
{
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var sb = new StringBuilder(text.Length);
        foreach (var raw in text.Trim())
        {
            var c = raw;
            if (c is >= '\u064B' and <= '\u065F' or '\u0670' or '\u0640') continue;      // tashkeel, dagger alef, tatweel
            if (c is 'أ' or 'إ' or 'آ' or 'ٱ') c = 'ا';
            else if (c == 'ة') c = 'ه';
            else if (c == 'ى') c = 'ي';
            else if (c is >= '\u0660' and <= '\u0669') c = (char)('0' + (c - '\u0660'));      // Arabic-Indic digits
            else if (c is >= '\u06F0' and <= '\u06F9') c = (char)('0' + (c - '\u06F0'));      // Persian digits
            else c = char.ToLowerInvariant(c);
            sb.Append(c);
        }
        return string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}
