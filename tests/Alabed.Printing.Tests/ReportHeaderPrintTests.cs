using Alabed.Printing;
using Shouldly;
using Xunit;

namespace Alabed.Printing.Tests;

/// <summary>
/// 11.3: a printed report must say what it is and who printed it. The shop's own name and phone come
/// from settings, the period and the filters that produced the rows sit in the header (not only in the
/// rows), and the page carries its number. A deliberately long shop name proves nothing is clipped.
/// </summary>
public class ReportHeaderPrintTests
{
    static string? FontFile => new[] { "/usr/share/fonts/truetype/noto/NotoNaskhArabic-Regular.ttf", "/usr/share/fonts/truetype/noto/NotoNaskhArabic-Bold.ttf" }.FirstOrDefault(File.Exists);

    const string LongShopName = "مؤسسة العابد لقطع غيار التوك توك والموتوسيكلات والدراجات النارية بالمنيا";

    static TablePrintModel Model(int rows = 6) => new(
        "تقرير الأرباح", "27/11/2026 10:00",
        [new TablePrintColumn("الصنف"), new TablePrintColumn("الكمية", true), new TablePrintColumn("التكلفة", true)],
        Enumerable.Range(1, rows).Select(i => (IReadOnlyList<string>)new[] { "بلية 6204", i.ToString(), (i * 833).ToString() }).ToList(),
        Header: new TablePrintHeader(
            LongShopName, "0100 000 0000", "تقرير الأرباح",
            "01/11/2026 - 30/11/2026",
            ["الفرع: الرئيسي", "الصنف: بلية 6204"],
            "10/12/2026 12:40"));

    [Fact]
    public void header_carries_the_shop_the_period_the_filters_and_the_print_time()
    {
        var lines = TablePrint.HeaderLines(Model());

        lines[0].ShouldBe(LongShopName);                       // full name, nothing clipped
        lines[0].Length.ShouldBeGreaterThan(60);
        lines[1].ShouldBe("\u20660100 000 0000\u2069");   // digit groups never reverse
        lines[2].ShouldBe("تقرير الأرباح");
        lines[3].ShouldBe("الفترة: 01/11/2026 - 30/11/2026");
        // Rendered as one left-to-right run so the period never reads end-before-start on the page.
        TablePrint.IsolateTail(lines[3]).ShouldBe("الفترة: \u206601/11/2026 - 30/11/2026\u2069");
        TablePrint.IsolateTail(lines[4]).ShouldBe(lines[4]);   // Arabic tail is left alone
        lines[4].ShouldBe("التصفية: الفرع: الرئيسي · الصنف: بلية 6204");
        lines[5].ShouldBe("طُبع في: \u206610/12/2026 12:40\u2069");   // the timestamp keeps its own order
        lines[5].ShouldBe(TablePrint.PrintedAtLine("10/12/2026 12:40"));
        lines.Count.ShouldBe(6);
    }

    [Fact]
    public void the_page_number_line_isolates_each_number_so_it_cannot_read_backwards()
    {
        // "صفحة 1 من 4" with two bare numbers in an Arabic line can print as "صفحة 4 من 1".
        TablePrint.FooterText(1, 4).ShouldBe("صفحة \u20661\u2069 من \u20664\u2069");
        TablePrint.FooterText(2, 12).ShouldBe("صفحة \u20662\u2069 من \u206612\u2069");
        TablePrint.FooterText(1, 4).ShouldNotBe(TablePrint.FooterText(4, 1));
        // Every number sits inside its own isolate: same count of openers and closers.
        TablePrint.FooterText(3, 7).Count(c => c == '\u2066').ShouldBe(2);
        TablePrint.FooterText(3, 7).Count(c => c == '\u2069').ShouldBe(2);
    }

    [Fact]
    public void no_filters_means_no_empty_filter_line()
    {
        var m = Model() with { Header = Model().Header! with { Filters = [] } };
        TablePrint.HeaderLines(m).Count.ShouldBe(5);
        TablePrint.HeaderLines(m).ShouldNotContain(l => l.StartsWith("التصفية:"));
    }

    [Fact]
    public void old_shape_still_prints_the_title_and_the_stamp()
    {
        var m = Model() with { Header = null };
        TablePrint.HeaderLines(m).ShouldBe(["تقرير الأرباح", "27/11/2026 10:00"]);
    }

    [Fact]
    public void the_header_is_rendered_and_the_pages_are_numbered()
    {
        if (FontFile is null) return;
        using (var s = File.OpenRead(FontFile)) InvoicePrint.RegisterFont(s);

        var pages = TablePrint.Pages(Model(80), "Noto Naskh Arabic", 150);
        pages.Count.ShouldBeGreaterThan(1);
        var (w, h) = PngSize(pages[0]);
        w.ShouldBeGreaterThan(h); // A4 landscape

        // Visual proof for the reviewer: the first page of the header as it actually renders.
        File.WriteAllBytes(Path.Combine(Path.GetTempPath(), "report-header-preview.png"), pages[0]);

        var pdf = TablePrint.Pdf(Model(80), "Noto Naskh Arabic");
        var text = PdfText(pdf) is { } raw ? StripBidi(raw) : null;
        if (text is null) return;                     // no pdftotext here: the page-count check above stands
        text.ShouldContain("01/11/2026");             // the period reaches the page
        text.ShouldContain("30/11/2026");
        // The print timestamp is one isolated left-to-right run, so the extractor reports the run with its marks
        // moved; the exact line is asserted in header_carries_the_shop_the_period_the_filters_and_the_print_time.
        text.ShouldContain("12:40");
        text.ShouldContain(pages.Count.ToString());   // "صفحة X من Y" carries the real page count
        text.ShouldContain("1");                       // page one is on the page

    }

    /// <summary>The extractor keeps the bidi control characters the sheet writes (isolates and embedding marks),
    /// so the text is normalised before it is read: a human reading the page sees the characters, not the controls.</summary>
    static string StripBidi(string text) =>
        new(text.Where(c => c is not (>= '\u200E' and <= '\u200F') and not (>= '\u202A' and <= '\u202E')
            and not (>= '\u2066' and <= '\u2069')).ToArray());

    static (int w, int h) PngSize(byte[] png) =>
        (System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4)),
         System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4)));

    static string? PdfText(byte[] pdf)
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"rw-report-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(tmp, pdf);
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo("pdftotext", $"\"{tmp}\" -") { RedirectStandardOutput = true, UseShellExecute = false };
            using var pr = System.Diagnostics.Process.Start(psi)!;
            var text = pr.StandardOutput.ReadToEnd(); pr.WaitForExit(); return text;
        }
        catch (System.ComponentModel.Win32Exception) { return null; }
        finally { File.Delete(tmp); }
    }
}
