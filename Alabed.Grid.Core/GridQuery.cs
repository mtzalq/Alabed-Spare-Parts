namespace Alabed.Grid;

/// <summary>One sort key; later entries break ties.</summary>
public sealed record GridSort(string Key, bool Descending = false);

/// <summary>Case-insensitive "contains" filter on one column (Arabic-safe ordinal comparison).</summary>
public sealed record GridFilter(string Key, string Contains)
{
    public bool Matches(IReadOnlyDictionary<string, object?> row) =>
        row.TryGetValue(Key, out var value)
        && Convert.ToString(value) is { } text
        && text.Contains(Contains, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// UI-independent query state for the grid: filters, sorting and paging in one place.
/// Report ViewModels bind against this (as the architecture plan describes), and the
/// WPF grid, the quick-search box and the export path all apply the same state, so
/// filtering on screen, in Excel and in print always agree. Runs without a UI.
/// </summary>
public sealed record GridQueryState
{
    public IReadOnlyList<GridFilter> Filters { get; init; } = Array.Empty<GridFilter>();

    public IReadOnlyList<GridSort> Sorts { get; init; } = Array.Empty<GridSort>();

    /// <summary>1-based page number.</summary>
    public int Page { get; init; } = 1;

    public int PageSize { get; init; } = 100;

    public GridQueryState WithFilter(string key, string contains) =>
        this with { Filters = Filters.Append(new GridFilter(key, contains)).ToList(), Page = 1 };

    public GridQueryState WithSort(string key, bool descending = false) =>
        this with { Sorts = new[] { new GridSort(key, descending) } };

    public GridQueryState ThenBy(string key, bool descending = false) =>
        this with { Sorts = Sorts.Append(new GridSort(key, descending)).ToList() };

    /// <summary>Apply filters, then sorts, then paging. Returns the page rows and the total row count before paging.</summary>
    public (IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows, int TotalCount) Apply(
        IEnumerable<IReadOnlyDictionary<string, object?>> rows)
    {
        var query = rows.Where(r => Filters.All(f => f.Matches(r))).ToList();
        var total = query.Count;

        var sorted = Sorts.Count == 0
            ? query
            : query.OrderBy(r => r, new RowComparer(Sorts)).ToList();

        var page = Math.Max(1, Page);
        var size = Math.Max(1, PageSize);
        return (sorted.Skip((page - 1) * size).Take(size).ToList(), total);
    }

    private sealed class RowComparer : IComparer<IReadOnlyDictionary<string, object?>>
    {
        private readonly IReadOnlyList<GridSort> sorts;

        public RowComparer(IReadOnlyList<GridSort> sorts) => this.sorts = sorts;

        public int Compare(IReadOnlyDictionary<string, object?>? x, IReadOnlyDictionary<string, object?>? y)
        {
            foreach (var sort in sorts)
            {
                var cmp = Comparer<object?>.Default.Compare(Value(x, sort.Key), Value(y, sort.Key));
                if (cmp != 0)
                {
                    return sort.Descending ? -cmp : cmp;
                }
            }

            return 0;
        }

        private static object? Value(IReadOnlyDictionary<string, object?>? row, string key) =>
            row is not null && row.TryGetValue(key, out var v) ? v : null;
    }
}
