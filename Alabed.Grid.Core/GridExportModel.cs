using System.Globalization;

namespace Alabed.Grid;

/// <summary>
/// A flat, renderer-agnostic table: exactly the visible columns, in display order.
/// <see cref="Rows"/> holds display strings for PDF/print; <see cref="RawRows"/>
/// holds typed values (integer minor units for money/quantity per PO-26) so the
/// Excel writer can convert with the column's scale and write real numbers.
/// </summary>
public sealed record ExportTable(
    string Title,
    IReadOnlyList<string> Headers,
    IReadOnlyList<IReadOnlyList<string>> Rows,
    IReadOnlyList<IReadOnlyList<object?>> RawRows,
    IReadOnlyList<string>? TotalsRow);

public static class GridExportModel
{
    /// <summary>Label placed in the totals row under the first visible column without an aggregate.</summary>
    public const string TotalsLabel = "الإجمالي";

    /// <summary>
    /// Build the table that Excel (ClosedXML), PDF (QuestPDF) and printing all consume,
    /// so what the user sees on screen is exactly what prints.
    /// </summary>
    public static ExportTable Build(
        string title,
        IReadOnlyList<GridColumnDef> orderedColumns,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> rows,
        bool includeTotals = true)
    {
        var visible = orderedColumns.Where(c => c.IsVisible).ToList();
        var headers = visible.Select(c => c.Header).ToList();

        var body = rows
            .Select(r => (IReadOnlyList<string>)visible
                .Select(c => Format(r.TryGetValue(c.Key, out var v) ? v : null, c))
                .ToList())
            .ToList();

        var rawBody = rows
            .Select(r => (IReadOnlyList<object?>)visible
                .Select(c => r.TryGetValue(c.Key, out var v) ? v : null)
                .ToList())
            .ToList();

        IReadOnlyList<string>? totals = null;
        if (includeTotals)
        {
            var sums = TotalsCalculator.Compute(visible, rows);
            if (sums.Count > 0)
            {
                var labelPlaced = false;
                totals = visible.Select(c =>
                {
                    if (sums.TryGetValue(c.Key, out var t))
                    {
                        return Format(t, c);
                    }

                    if (!labelPlaced)
                    {
                        labelPlaced = true;
                        return TotalsLabel;
                    }

                    return string.Empty;
                }).ToList();
            }
        }

        return new ExportTable(title, headers, body, rawBody, totals);
    }

    /// <summary>Format a value for display/print/PDF using the column's type and scale.</summary>
    public static string Format(object? value, GridColumnDef column) => value switch
    {
        null => string.Empty,
        long l when column.Type is GridColumnType.Money or GridColumnType.Quantity or GridColumnType.Integer
            => ScaledNumber.Format(l, column.EffectiveScale, trimTrailingZeros: column.Type == GridColumnType.Quantity),
        int i when column.Type is GridColumnType.Money or GridColumnType.Quantity or GridColumnType.Integer
            => ScaledNumber.Format(i, column.EffectiveScale, trimTrailingZeros: column.Type == GridColumnType.Quantity),
        DateTime dt => dt.ToString(column.DefaultFormat, CultureInfo.InvariantCulture),
        DateOnly d => d.ToString(column.DefaultFormat, CultureInfo.InvariantCulture),
        bool b => b ? "نعم" : "لا",
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty,
    };
}
