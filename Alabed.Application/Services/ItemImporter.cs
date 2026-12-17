using Alabed.Domain.Common;

namespace Alabed.Application.Services;

/// <summary>One imported item: its verbatim name and how many file rows it merged (1 = appeared once).</summary>
public sealed record ImportedItemName(string Name, int DuplicateCount);

/// <summary>A normalized near-spelling pair the user must confirm in the duplicates-review screen (PO-45). Never auto-merged; "split" keeps both.</summary>
public sealed record MergeSuggestion(string Keep, string Candidate);

public sealed record ItemImportResult(IReadOnlyList<ImportedItemName> Items, IReadOnlyList<MergeSuggestion> Suggestions);

/// <summary>
/// MD-08/PO-45: imports item names from a file (name column). Verbatim duplicates (after
/// trim) merge automatically with a duplicate count. Names that collide only after SAL-19
/// normalization are returned as merge SUGGESTIONS for user confirmation, never merged.
/// First occurrence order is preserved.
/// </summary>
public static class ItemImporter
{
    public static ItemImportResult Import(IEnumerable<string> rows)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var row in rows)
        {
            var name = Clean(row);
            if (name.Length == 0)
                continue;
            if (counts.TryGetValue(name, out var n))
                counts[name] = n + 1;
            else
            {
                counts[name] = 1;
                order.Add(name);
            }
        }

        var items = order.Select(name => new ImportedItemName(name, counts[name])).ToList();

        var suggestions = new List<MergeSuggestion>();
        var byNormalized = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in order)
        {
            var key = ArabicNormalizer.Normalize(name);
            if (byNormalized.TryGetValue(key, out var existing))
                suggestions.Add(new MergeSuggestion(existing, name));
            else
                byNormalized[key] = name;
        }

        return new ItemImportResult(items, suggestions);
    }

    /// <summary>Trim edges and collapse inner whitespace runs to one space (G54 checklist: تنظيف المسافات).</summary>
    private static string Clean(string row) =>
        string.Join(' ', row.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
