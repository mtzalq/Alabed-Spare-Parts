using System.Globalization;
using System.Text;

namespace Alabed.Domain.Common;

/// <summary>
/// Tolerant Arabic normalization (SAL-19 / PO-32/33): hamza variants (أ إ آ ٱ) fold to bare ا,
/// ة folds to ه, ى to ي, ؤ to و, ئ to ي, diacritics (harakat, shadda, tanween) are stripped,
/// tatweel removed, whitespace collapsed. Used by the item search index and the importer's
/// near-spelling merge suggestions. Search-time matching is always done on normalized forms.
/// </summary>
public static class ArabicNormalizer
{
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        var decomposed = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        char pendingSpace = '\0';
        foreach (var ch in decomposed)
        {
            if (char.IsWhiteSpace(ch))
            {
                pendingSpace = ' ';
                continue;
            }

            var category = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark)
                continue; // diacritics

            var mapped = ch switch
            {
                '\u0623' or '\u0625' or '\u0622' or '\u0671' => '\u0627', // hamza variants -> alef
                '\u0629' => '\u0647',                                     // ta marbuta -> ha
                '\u0649' => '\u064A',                                     // alef maksura -> ya
                '\u0624' => '\u0648',                                     // hamza on waw -> waw
                '\u0626' => '\u064A',                                     // hamza on ya -> ya
                '\u0640' => '\0',                                         // tatweel
                _ => ch,
            };
            if (mapped == '\0')
                continue;

            if (pendingSpace != '\0' && sb.Length > 0)
                sb.Append(pendingSpace);
            pendingSpace = '\0';
            sb.Append(mapped);
        }

        return sb.ToString();
    }

    /// <summary>Normalized equality: the comparison rule for tolerant search and merge detection.</summary>
    public static bool Equivalent(string? a, string? b) =>
        string.Equals(Normalize(a), Normalize(b), StringComparison.Ordinal);
}
