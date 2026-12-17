namespace Alabed.Grid;

/// <summary>
/// Computes footer totals over row dictionaries using each column's Aggregate.
/// PO-26: values are integer minor units; totals are integer arithmetic (long),
/// no decimal math anywhere.
/// </summary>
public static class TotalsCalculator
{
    public static IReadOnlyDictionary<string, long> Compute(
        IReadOnlyList<GridColumnDef> columns,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> rows)
    {
        var totals = new Dictionary<string, long>();
        foreach (var col in columns.Where(c => c.Aggregate != GridAggregate.None))
        {
            var values = rows
                .Select(r => r.TryGetValue(col.Key, out var v) ? v : null)
                .ToList();
            var present = values.Where(v => v is not null).ToList();

            long total = col.Aggregate switch
            {
                GridAggregate.Sum => values.Sum(ToLong),
                GridAggregate.Count => present.Count,
                GridAggregate.Average => present.Count == 0 ? 0L : present.Sum(ToLong) / present.Count,
                _ => 0L,
            };
            totals[col.Key] = total;
        }

        return totals;
    }

    private static long ToLong(object? value) => value switch
    {
        null => 0L,
        long l => l,
        int i => i,
        string s when long.TryParse(s, out var parsed) => parsed,
        _ => 0L,
    };
}
