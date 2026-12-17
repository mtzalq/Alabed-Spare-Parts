using System.Text.Json;

namespace Alabed.Grid;

public sealed record GridColumnLayout(string Key, bool IsVisible, int DisplayOrder, double Width);

/// <summary>Saved layout of one screen's grid for one user.</summary>
public sealed record GridLayout
{
    public int Version { get; init; } = 1;

    /// <summary>Screen identifier, e.g. "SalesInvoice.Lines" or "Reports.CustomerLedger".</summary>
    public required string ScreenKey { get; init; }

    public List<GridColumnLayout> Columns { get; init; } = new();
}

/// <summary>
/// Save/load a user's grid layout (visibility, order, width) as JSON and reconcile
/// it with the screen's current column definitions.
/// </summary>
public static class GridLayoutStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static string Serialize(GridLayout layout) => JsonSerializer.Serialize(layout, Options);

    /// <summary>Returns null on corrupt or incompatible JSON; callers fall back to defaults.</summary>
    public static GridLayout? Deserialize(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<GridLayout>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Reconcile a stored layout with the screen's current columns, sorted by effective
    /// display order. Unknown stored keys are dropped (column removed from the screen);
    /// new columns are appended at the end with their declared defaults. A null layout
    /// (first run or corrupt file) returns the declared defaults unchanged.
    /// </summary>
    public static IReadOnlyList<GridColumnDef> Apply(IReadOnlyList<GridColumnDef> defs, GridLayout? layout)
    {
        var result = new List<(GridColumnDef Def, int Order, bool Visible, double Width)>();
        var used = new HashSet<string>();

        if (layout is not null)
        {
            foreach (var col in layout.Columns.OrderBy(c => c.DisplayOrder))
            {
                var def = defs.FirstOrDefault(d => d.Key == col.Key);
                if (def is null)
                {
                    continue;
                }

                used.Add(col.Key);
                result.Add((def, col.DisplayOrder, col.IsVisible, col.Width > 0 ? col.Width : def.Width));
            }
        }

        var nextOrder = result.Count == 0 ? 0 : result.Max(r => r.Order) + 1;
        foreach (var def in defs.Where(d => !used.Contains(d.Key)))
        {
            result.Add((def, nextOrder++, def.IsVisible, def.Width));
        }

        return result
            .OrderBy(r => r.Order)
            .Select(r => r.Def with { IsVisible = r.Visible, Width = r.Width })
            .ToList();
    }

    /// <summary>Capture the current effective state of ordered columns into a layout for saving.</summary>
    public static GridLayout Capture(string screenKey, IReadOnlyList<GridColumnDef> orderedColumns) =>
        new()
        {
            ScreenKey = screenKey,
            Columns = orderedColumns
                .Select((c, i) => new GridColumnLayout(c.Key, c.IsVisible, i, c.Width))
                .ToList(),
        };
}
