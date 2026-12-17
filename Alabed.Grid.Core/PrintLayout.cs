namespace Alabed.Grid;

/// <summary>
/// Paper/print profile. Points are 1/72 inch, the unit WPF's print stack uses.
/// The 80mm receipt profile is a continuous roll: no pagination, no page numbers.
/// </summary>
public sealed record PrintProfile
{
    public const double ReceiptPaperMm = 80;
    public const double ReceiptMarginMm = 4;

    public required string Key { get; init; }

    /// <summary>Printable page width in points (paper minus margins).</summary>
    public required double PrintableWidthPoints { get; init; }

    /// <summary>Printable page height in points; 0 means a continuous roll (receipts).</summary>
    public required double PrintableHeightPoints { get; init; }

    public double HeaderHeightPoints { get; init; } = 28;
    public double RowHeightPoints { get; init; } = 22;
    public double TotalsHeightPoints { get; init; } = 26;
    public double FooterHeightPoints { get; init; } = 20;

    public bool RepeatHeader { get; init; } = true;
    public bool ShowPageNumbers { get; init; } = true;

    /// <summary>Margin on each side, in points. Used by the PDF renderer.</summary>
    public double MarginPoints { get; init; } = 12 * 72.0 / 25.4;

    /// <summary>Physical paper width in mm (label only; layout uses the printable width).</summary>
    public double PaperWidthMm { get; init; }

    public bool IsContinuousRoll => PrintableHeightPoints <= 0;

    /// <summary>A4 portrait: 210mm x 297mm with 12mm margins.</summary>
    public static readonly PrintProfile A4Portrait = new()
    {
        Key = "a4-portrait",
        PaperWidthMm = 210,
        PrintableWidthPoints = (210 - 24) * 72.0 / 25.4,
        PrintableHeightPoints = (297 - 24) * 72.0 / 25.4,
    };

    /// <summary>A4 landscape: 297mm x 210mm with 12mm margins.</summary>
    public static readonly PrintProfile A4Landscape = new()
    {
        Key = "a4-landscape",
        PaperWidthMm = 297,
        PrintableWidthPoints = (297 - 24) * 72.0 / 25.4,
        PrintableHeightPoints = (210 - 24) * 72.0 / 25.4,
    };

    /// <summary>
    /// The ONE place that defines the 80mm receipt (PO-18: it is only a paper size).
    /// 80mm is the paper width; ~72mm is the printable width (4mm margin each side).
    /// Continuous roll, no page numbers, rendered by the same QuestPDF route as A4.
    /// </summary>
    public static readonly PrintProfile Receipt80 = new()
    {
        Key = "receipt-80",
        PaperWidthMm = ReceiptPaperMm,
        MarginPoints = ReceiptMarginMm * 72.0 / 25.4,
        PrintableWidthPoints = (ReceiptPaperMm - 2 * ReceiptMarginMm) * 72.0 / 25.4,
        PrintableHeightPoints = 0,
        HeaderHeightPoints = 18,
        RowHeightPoints = 16,
        TotalsHeightPoints = 18,
        FooterHeightPoints = 0,
        RepeatHeader = false,
        ShowPageNumbers = false,
    };
}

/// <summary>One printed page: the row range it carries (start index inclusive, count).</summary>
public sealed record PrintPage(int StartRow, int RowCount, bool HasTotals);

/// <summary>
/// Print layout math shared by the WPF print path and the tests: proportional column
/// widths and page breaks. The WPF layer (AlabedPaginator, a DocumentPaginator) applies
/// these numbers when building the FixedDocument; it owns no layout decisions of its own.
/// </summary>
public static class PrintLayout
{
    /// <summary>
    /// Allocate the printable width across the visible columns proportionally to their
    /// grid widths, clamped to a minimum. The result never exceeds the printable width.
    /// </summary>
    public static IReadOnlyList<double> ColumnWidths(
        IReadOnlyList<GridColumnDef> visibleColumns,
        PrintProfile profile,
        double minWidthPoints = 36)
    {
        if (visibleColumns.Count == 0)
        {
            return Array.Empty<double>();
        }

        var total = visibleColumns.Sum(c => Math.Max(c.Width, 1));
        var widths = visibleColumns
            .Select(c => Math.Max(profile.PrintableWidthPoints * Math.Max(c.Width, 1) / total, minWidthPoints))
            .ToList();

        // If the minimum clamps overflowed the page, scale everything down proportionally.
        var sum = widths.Sum();
        if (sum > profile.PrintableWidthPoints)
        {
            var factor = profile.PrintableWidthPoints / sum;
            widths = widths.Select(w => w * factor).ToList();
        }

        return widths;
    }

    /// <summary>
    /// Break rows into pages. A continuous roll returns a single page carrying all rows.
    /// The totals row always sits on the last page; the header repeats on every page
    /// when the profile asks for it.
    /// </summary>
    public static IReadOnlyList<PrintPage> Paginate(int rowCount, bool hasTotals, PrintProfile profile)
    {
        if (profile.IsContinuousRoll)
        {
            return new[] { new PrintPage(0, rowCount, hasTotals) };
        }

        var usable = profile.PrintableHeightPoints
            - profile.HeaderHeightPoints
            - (profile.ShowPageNumbers ? profile.FooterHeightPoints : 0);

        var pages = new List<PrintPage>();
        var start = 0;
        while (start < rowCount || (pages.Count == 0 && hasTotals))
        {
            var isLastCandidate = true;
            var capacity = (int)Math.Floor((usable - (hasTotals ? profile.TotalsHeightPoints : 0)) / profile.RowHeightPoints);
            capacity = Math.Max(capacity, 1);

            var count = Math.Min(capacity, rowCount - start);
            var last = start + count >= rowCount;
            if (!last)
            {
                // Not the last page: no totals reservation needed, refill capacity.
                capacity = Math.Max((int)Math.Floor(usable / profile.RowHeightPoints), 1);
                count = Math.Min(capacity, rowCount - start);
                isLastCandidate = start + count >= rowCount;
            }

            pages.Add(new PrintPage(start, count, hasTotals && isLastCandidate));
            start += count;
            if (count == 0 && !(pages.Count == 1 && rowCount == 0))
            {
                break;
            }
        }

        return pages;
    }
}
