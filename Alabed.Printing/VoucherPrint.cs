using System.Globalization;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Alabed.Printing;

/// <summary>
/// Everything a printed voucher (سند قبض / سند صرف) shows, already formatted as text so the screen, the A5 sheet
/// and the PDF cannot disagree. The amount in words is derived from the same digits that are printed
/// (<see cref="VoucherPrint.WordsFor"/>), never typed twice.
/// </summary>
public sealed record VoucherPrintModel(
    string ShopName, string ShopPhone,
    string Title, string Number,
    string Date, string Time,
    string PartyLabel, string PartyName,
    string Amount, string AmountInWords,
    string MethodName,
    string? Notes = null,
    /// <summary>"من فاتورة 1042" when the voucher was taken against an invoice; empty otherwise.</summary>
    string? SourceNote = null,
    /// <summary>The party's balance after this voucher, already worded; null when the balance does not apply.</summary>
    string? BalanceNote = null,
    string PrintedAt = "",
    /// <summary>A voided voucher prints as a void: the bar carries the reason and the void time, never a clean receipt.</summary>
    bool IsVoided = false, string? VoidReason = null, string? VoidedAt = null,
    /// <summary>The invoices this voucher actually settled, in the order the payment was distributed. Empty or null
    /// means the voucher is on account: the sheet then prints no distribution section at all, never an empty one.</summary>
    IReadOnlyList<VoucherAllocationRow>? AllocatedTo = null,
    /// <summary>The part of the voucher that settled nothing (paid on account). Printed under the distribution
    /// total only when it is not zero, so a reader never thinks the whole voucher went to the invoices listed.</summary>
    long UnallocatedPiastres = 0);

/// <summary>One row of the voucher's distribution table: the invoice it settled and how much of the voucher went to it.
/// The amount is kept in piastres so the section's total is the sum of the printed rows, not a second figure typed in.</summary>
public sealed record VoucherAllocationRow(string? DocumentNumber, string DateText, long AmountPiastres);

/// <summary>One engine for the voucher: preview, PDF and paper (A5 portrait by default), RTL, the bundled Arabic font.</summary>
public static class VoucherPrint
{
    private const float Pt = 72f / 25.4f;

    public static void RegisterFont(Stream ttf) => InvoicePrint.RegisterFont(ttf);

    public static byte[] Pdf(VoucherPrintModel m, PaperKind paper, string font) { Init(); return Build(m, paper, font).GeneratePdf(); }

    public static IReadOnlyList<byte[]> Pages(VoucherPrintModel m, PaperKind paper, string font, int dpi = 300)
    { Init(); return Build(m, paper, font).GenerateImages(new ImageGenerationSettings { ImageFormat = ImageFormat.Png, RasterDpi = dpi }).ToList(); }

    private static void Init() => QuestPDF.Settings.License = LicenseType.Community;

    /// <summary>The words for a printed amount: "1,250.00" becomes the tafqit of exactly 125,000 piastres.
    /// The screen must call this and print the result, so the words and the digits cannot drift apart.</summary>
    public static string WordsFor(string amountText)
    {
        var clean = (amountText ?? "").Replace(",", "").Replace("٫", ".").Trim();
        if (!decimal.TryParse(clean, NumberStyles.Number, CultureInfo.InvariantCulture, out var pounds)) return "";
        var piastres = (long)Math.Round(pounds * 100m, 0, MidpointRounding.AwayFromZero);
        return Tafqeet.Amount(piastres);
    }

    /// <summary>The header lines as they are rendered: shop name, shop phone, title and number, date and time.</summary>
    public static IReadOnlyList<string> HeaderLines(VoucherPrintModel m) =>
    [
        m.ShopName, Bidi.Isolate(m.ShopPhone), m.Title, "رقم: " + (string.IsNullOrWhiteSpace(m.Number) ? "-" : m.Number),
        "التاريخ: " + Bidi.Isolate(m.Date), "الوقت: " + m.Time,
    ];

    /// <summary>The void bar's exact text, or null on a live voucher.</summary>
    public static string? VoidBanner(VoucherPrintModel m) => m.IsVoided
        ? $"سند ملغي - السبب: {(string.IsNullOrWhiteSpace(m.VoidReason) ? "(مش مذكور)" : m.VoidReason)}" +
          (string.IsNullOrWhiteSpace(m.VoidedAt) ? "" : $" · بتاريخ {Bidi.Isolate(m.VoidedAt)}")
        : null;

    /// <summary>The voucher's own footer line. The report header renders the identical text through the same
    /// function, so the two sheets cannot word or order the print time differently.</summary>
    public static string FooterText(VoucherPrintModel m) => TablePrint.PrintedAtLine(m.PrintedAt);

    /// <summary>An amount in piastres as the sheet prints it: two decimals, no thousands separators, Latin digits.</summary>
    public static string Money(long piastres) =>
        (piastres / 100m).ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>The distribution rows as printed: invoice number (a hyphen when the document is unnumbered),
    /// the invoice's own date, and the part of the voucher that settled it. Empty when nothing was distributed.</summary>
    public static IReadOnlyList<(string Document, string Date, string Amount)> AllocationRows(VoucherPrintModel m) =>
        (m.AllocatedTo ?? []).Select(a => (
            string.IsNullOrWhiteSpace(a.DocumentNumber) ? "-" : a.DocumentNumber!,
            a.DateText,
            Money(a.AmountPiastres))).ToList();

    /// <summary>The distribution total, or null when there is no distribution section to print.</summary>
    public static string? AllocationTotalText(VoucherPrintModel m) =>
        (m.AllocatedTo ?? []).Count == 0
            ? null
            : "إجمالي الموزع: " + Money((m.AllocatedTo ?? []).Sum(a => a.AmountPiastres));

    /// <summary>The "paid on account" line under the total, or null when the whole voucher was distributed.</summary>
    public static string? UnallocatedLine(VoucherPrintModel m) =>
        (m.AllocatedTo ?? []).Count == 0 || m.UnallocatedPiastres == 0
            ? null
            : "غير موزع (على الحساب): " + Money(m.UnallocatedPiastres);

    /// <summary>The "source" line, or null when it must not print. A voucher distributed over more than one invoice
    /// prints no source line at all: naming one invoice over a table that lists two contradicts itself on the
    /// customer's sheet, and the table already says which invoices were settled.</summary>
    public static string? SourceNoteText(VoucherPrintModel m) =>
        string.IsNullOrWhiteSpace(m.SourceNote) || (m.AllocatedTo ?? []).Count > 1 ? null : m.SourceNote;

    /// <summary>The body lines in print order, label and value, so the sheet and a test read the same list.</summary>
    public static IReadOnlyList<(string Label, string Value)> BodyLines(VoucherPrintModel m)
    {
        var rows = new List<(string, string)>
        {
            (m.PartyLabel, m.PartyName),
            ("طريقة الدفع", m.MethodName),
            ("المبلغ", Bidi.Isolate(m.Amount)),
        };
        if (SourceNoteText(m) is { } source) rows.Add(("المصدر", source));
        if (!string.IsNullOrWhiteSpace(m.Notes)) rows.Add(("ملاحظات", m.Notes!));
        return rows;
    }

    public static Document Build(VoucherPrintModel m, PaperKind paper, string font) => Document.Create(c =>
    {
        c.Page(p =>
        {
            p.Size(paper == PaperKind.A4 ? PageSizes.A4 : PageSizes.A5);
            p.Margin((paper == PaperKind.A4 ? 12f : 10f) * Pt);
            p.DefaultTextStyle(x => x.FontFamily(font).FontSize(paper == PaperKind.A4 ? 11 : 10));
            p.ContentFromRightToLeft();
            p.Content().Element(e => Sheet(e, m, paper));
        });
    });

    private static void Sheet(IContainer root, VoucherPrintModel m, PaperKind paper)
    {
        var big = paper == PaperKind.A4;
        root.Column(col =>
        {
            col.Spacing(6);
            if (VoidBanner(m) is { } banner)
                col.Item().Border(1.4f).BorderColor(Colors.Red.Darken2).Padding(5)
                    .Text(banner).FontSize(big ? 11 : 9.5f).Bold().FontColor(Colors.Red.Darken2);

            col.Item().Row(r =>
            {
                r.RelativeItem().Column(c =>
                {
                    c.Item().Text(m.ShopName).FontSize(big ? 17 : 14).Bold();
                    if (!string.IsNullOrWhiteSpace(m.ShopPhone)) c.Item().Text(Bidi.Isolate(m.ShopPhone)).FontSize(8).FontColor(Colors.Grey.Darken2);
                });
                r.ConstantItem(big ? 160 : 130).Column(c =>
                {
                    c.Item().AlignLeft().Text(m.Title).FontSize(big ? 15 : 12.5f).Bold();
                    c.Item().AlignLeft().Text("رقم: " + (string.IsNullOrWhiteSpace(m.Number) ? "-" : m.Number)).FontSize(8.5f);
                    c.Item().AlignLeft().Text("التاريخ: " + Bidi.Isolate(m.Date)).FontSize(8.5f);
                    c.Item().AlignLeft().Text("الوقت: " + m.Time).FontSize(8.5f);
                });
            });
            col.Item().LineHorizontal(1.5f);

            foreach (var (label, value) in BodyLines(m))
                col.Item().Row(r =>
                {
                    var k = r.ConstantItem(big ? 110 : 90).Text(label + ":");
                    var v = r.RelativeItem().Text(value);
                    if (label == "المبلغ") { k.Bold(); v.Bold().FontSize(big ? 14 : 12.5f); }
                });

            col.Item().Border(0.7f).BorderColor(Colors.Grey.Darken1).Padding(6).Text(m.AmountInWords).FontSize(big ? 10 : 9);

            if (AllocationRows(m) is { Count: > 0 } rows)
            {
                col.Item().PaddingTop(2).Text("توزيع المبلغ على الفواتير").Bold().FontSize(big ? 10 : 9);
                col.Item().Row(r =>
                {
                    r.RelativeItem(2).Text("الفاتورة").FontSize(8.5f).FontColor(Colors.Grey.Darken2);
                    r.RelativeItem(2).Text("التاريخ").FontSize(8.5f).FontColor(Colors.Grey.Darken2);
                    r.ConstantItem(big ? 90 : 70).AlignLeft().Text("المبلغ").FontSize(8.5f).FontColor(Colors.Grey.Darken2);
                });
                foreach (var row in rows)
                    col.Item().Row(r =>
                    {
                        r.RelativeItem(2).Text(row.Document);
                        r.RelativeItem(2).Text(row.Date);
                        r.ConstantItem(big ? 90 : 70).AlignLeft().Text(row.Amount);
                    });
                col.Item().BorderTop(0.5f).BorderColor(Colors.Grey.Medium).PaddingTop(2).Row(r =>
                {
                    r.RelativeItem().Text(AllocationTotalText(m)!).Bold().FontSize(big ? 10 : 9);
                });
                if (UnallocatedLine(m) is { } onAccount)
                    col.Item().Text(onAccount).FontSize(big ? 10 : 9).FontColor(Colors.Grey.Darken2);
            }

            if (!string.IsNullOrWhiteSpace(m.BalanceNote))
                col.Item().Text(m.BalanceNote).Bold().FontSize(big ? 10 : 9);

            if (!string.IsNullOrWhiteSpace(m.PrintedAt))
                col.Item().BorderTop(0.5f).BorderColor(Colors.Grey.Medium).PaddingTop(3)
                    .Text(FooterText(m)).FontSize(8).FontColor(Colors.Grey.Darken2);
        });
    }
}
