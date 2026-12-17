using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Alabed.Printing;

/// <summary>One column of a table report. Numeric columns are left-aligned so Latin digits line up under RTL.</summary>
public sealed record TablePrintColumn(string Header, bool Numeric = false, float Weight = 1f);

/// <summary>Who and what: the shop's own name and phone from settings, the period and the filters that
/// produced the rows, and when the page was printed. All of it belongs in the header, not only in the rows.</summary>
public sealed record TablePrintHeader(
    string ShopName, string ShopPhone, string Title,
    string Period, IReadOnlyList<string>? Filters, string PrintedAt);

/// <summary>A plain table report (list screens): title, a day/date/time stamp, headers and text rows. All values pre-formatted.
/// When <see cref="Header"/> is set the page carries the full report header (shop, period, filters, print time) instead of
/// the single stamp line, and the footer numbers the pages.</summary>
public sealed record TablePrintModel(
    string Title, string StampText,
    IReadOnlyList<TablePrintColumn> Columns,
    IReadOnlyList<IReadOnlyList<string>> Rows,
    string? FooterNote = null,
    TablePrintHeader? Header = null);

/// <summary>One engine for the table lists: preview, PDF and paper (A4 landscape, RTL, the bundled Arabic font).</summary>
public static class TablePrint
{
    public static byte[] Pdf(TablePrintModel m, string font) { Init(); return Build(m, font).GeneratePdf(); }

    /// <summary>One PNG per page, for the preview window and for printing.</summary>
    public static IReadOnlyList<byte[]> Pages(TablePrintModel m, string font, int dpi = 300)
    { Init(); return Build(m, font).GenerateImages(new ImageGenerationSettings { ImageFormat = ImageFormat.Png, RasterDpi = dpi }).ToList(); }

    private static void Init() => QuestPDF.Settings.License = LicenseType.Community;

    /// <summary>The exact page-number line the footer renders, with each number isolated as its own
    /// left-to-right run so "صفحة 1 من 4" can never print as "صفحة 4 من 1".</summary>
    public static string FooterText(int page, int total) =>
        "صفحة " + Bidi.Isolate(page.ToString()) + " من " + Bidi.Isolate(total.ToString());

    /// <summary>The exact "printed at" line: the report header and the voucher footer both render this one
    /// function, so the two sheets cannot drift apart, and the timestamp is a single left-to-right run.</summary>
    public static string PrintedAtLine(string printedAt) => "طُبع في: " + Bidi.Isolate(printedAt);

    /// <summary>The exact header strings the page renders, in order: shop name, shop phone, title,
    /// period, filters (when any) and the print timestamp. The page renders these and nothing else,
    /// so a test can assert the header without reading pixels.</summary>
    /// <summary>A date range or a timestamp is a left-to-right run inside a right-to-left line, so the engine
    /// would otherwise lay "01/11/2026 - 30/11/2026" out backwards and the period would read end-before-start.
    /// The tail after the Arabic label is isolated when it holds no Arabic letters; Arabic stays untouched.</summary>
    public static string IsolateTail(string line) => Bidi.IsolateTail(line);

    public static IReadOnlyList<string> HeaderLines(TablePrintModel m)
    {
        if (m.Header is not { } h) return [m.Title, m.StampText];
        var lines = new List<string> { h.ShopName, Bidi.Isolate(h.ShopPhone), h.Title, "الفترة: " + h.Period };
        if (h.Filters is { Count: > 0 } filters) lines.Add("التصفية: " + string.Join(" · ", filters));
        lines.Add(PrintedAtLine(h.PrintedAt));
        return lines;
    }

    public static Document Build(TablePrintModel m, string font) => Document.Create(c =>
    {
        c.Page(p =>
        {
            p.Size(PageSizes.A4.Landscape());
            p.Margin(10f * 72f / 25.4f);
            p.DefaultTextStyle(x => x.FontFamily(font).FontSize(9.5f));
            p.ContentFromRightToLeft();
            p.Content().Column(col =>
            {
                col.Spacing(6);
                if (m.Header is not null)
                {
                    var lines = HeaderLines(m);
                    col.Item().Row(r =>
                    {
                        r.RelativeItem().Text(lines[0]).FontSize(14).Bold();
                        r.ConstantItem(240).AlignLeft().Text(lines[1]).FontSize(8.5f).FontColor(Colors.Grey.Darken2);
                    });
                    col.Item().Text(lines[2]).FontSize(11).Bold();
                    foreach (var line in lines.Skip(3))
                        col.Item().Text(IsolateTail(line)).FontSize(8.5f).FontColor(Colors.Grey.Darken2);
                }
                else
                    col.Item().Row(r =>
                    {
                        r.RelativeItem().Text(m.Title).FontSize(15).Bold();
                        r.ConstantItem(240).AlignLeft().Text(m.StampText).FontSize(8.5f).FontColor(Colors.Grey.Darken2);
                    });
                col.Item().LineHorizontal(1.2f);
                col.Item().Table(t =>
                {
                    t.ColumnsDefinition(d => { foreach (var c in m.Columns) d.RelativeColumn(c.Weight); });
                    foreach (var c in m.Columns)
                        t.Cell().Background(Colors.Black).Padding(4).Text(c.Header).FontColor(Colors.White).Bold();
                    foreach (var row in m.Rows)
                        for (var i = 0; i < m.Columns.Count; i++)
                        {
                            var cell = t.Cell().BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten1).PaddingVertical(3).PaddingHorizontal(2);
                            var text = i < row.Count ? row[i] : "";
                            if (m.Columns[i].Numeric) cell.AlignLeft().Text(text);
                            else cell.Text(text);
                        }
                });
                if (!string.IsNullOrWhiteSpace(m.FooterNote))
                    col.Item().BorderTop(0.5f).BorderColor(Colors.Grey.Medium).PaddingTop(3).Text(m.FooterNote).FontSize(8).FontColor(Colors.Grey.Darken2);
            });
            p.Footer().AlignCenter().Text(t =>
            {
                // Each number is its own left-to-right run inside the Arabic sentence, or the two swap places
                // and the page reads "صفحة 4 من 1".
                t.Span("صفحة "); t.Span(Bidi.Lri.ToString()); t.CurrentPageNumber(); t.Span(Bidi.Pdi + " من " + Bidi.Lri);
                t.TotalPages(); t.Span(Bidi.Pdi.ToString());
            });
        });
    });
}
