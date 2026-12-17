using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Alabed.Printing;

public enum PaperKind { A5, A4, Receipt80 }

public sealed record PrintLine(string Name, string Unit, string Quantity, string Price, string Discount, string Total);

/// <summary>Everything the printed invoice shows, already formatted as text so screen, A5/A4, PDF and 80mm cannot disagree (T-PRN-04b).</summary>
public sealed record InvoicePrintModel(
    string ShopName, string ShopDetails,
    string Title, string Number, string Date,
    string Customer, string PaymentType,
    IReadOnlyList<PrintLine> Lines,
    string Subtotal, string DiscountAmount, string Net, string Paid, string Remaining,
    string AmountInWords,
    string? Received = null, string? Change = null,
    string? BalanceNote = null, string? FooterNote = null,
    bool ShowDiscountColumn = true, bool IsTraining = false,
    /// <summary>Invoice date + picked time; feeds the export file name (فاتورة-{number} {yyyy-MM-dd h-mm ص/م}.pdf).</summary>
    DateTime? FileStamp = null,
    /// <summary>Purchases only: extra charges (shipping etc.) added after the discount. Null/blank = no row, so sales prints are unchanged. Net already includes it.</summary>
    string? OtherCharges = null,
    /// <summary>The label before the party name: "العميل" for sales (default), "المورد" for purchases.</summary>
    string PartyLabel = "العميل",
    /// <summary>Set (e.g. "معدّلة (تعديل رقم 2)") only for a posted invoice that was edited; printed in the footer. Null = never edited.</summary>
    string? RevisionLabel = null,
    /// <summary>What came back on this invoice (posted returns linked to it), already formatted. Null/blank = no row, so a
    /// sheet without returns prints exactly as before. The customer must see where the difference went: net minus returns
    /// minus paid is the amount on account.</summary>
    string? Returns = null);

/// <summary>One engine for preview, PDF and paper: QuestPDF, RTL, one bundled Arabic font. The 80mm receipt is only a paper size (PO-18).</summary>
public static class InvoicePrint
{
    public const double ReceiptPaperMm = 80, ReceiptMarginMm = 4;
    private const float Pt = 72f / 25.4f;

    public static void RegisterFont(Stream ttf) => QuestPDF.Drawing.FontManager.RegisterFontFromStream(ttf);

    public static byte[] Pdf(InvoicePrintModel m, PaperKind paper, string font) { Init(); return Build(m, paper, font).GeneratePdf(); }

    /// <summary>One PNG per page. 80mm gets one continuous page.</summary>
    public static IReadOnlyList<byte[]> Pages(InvoicePrintModel m, PaperKind paper, string font, int dpi = 300)
    { Init(); return Build(m, paper, font).GenerateImages(new ImageGenerationSettings { ImageFormat = ImageFormat.Png, RasterDpi = dpi }).ToList(); }

    private static void Init() => QuestPDF.Settings.License = LicenseType.Community;

    public static Document Build(InvoicePrintModel m, PaperKind paper, string font) => Document.Create(c =>
    {
        c.Page(p =>
        {
            if (paper == PaperKind.Receipt80)
            {
                p.ContinuousSize((float)ReceiptPaperMm * Pt);
                p.Margin((float)ReceiptMarginMm * Pt);
            }
            else
            {
                p.Size(paper == PaperKind.A5 ? PageSizes.A5 : PageSizes.A4);
                p.Margin((paper == PaperKind.A5 ? 10f : 12f) * Pt);
            }
            p.DefaultTextStyle(x => x.FontFamily(font).FontSize(paper == PaperKind.Receipt80 ? 8 : paper == PaperKind.A5 ? 9 : 10.5f));
            p.ContentFromRightToLeft();
            if (paper == PaperKind.Receipt80) p.Content().Element(e => Receipt(e, m));
            else p.Content().Element(e => Sheet(e, m, paper));
        });
    });

    private static void Sheet(IContainer root, InvoicePrintModel m, PaperKind paper)
    {
        var big = paper == PaperKind.A4;
        root.Column(col =>
        {
            col.Spacing(6);
            col.Item().Row(r =>
            {
                r.RelativeItem().Column(c =>
                {
                    c.Item().Text(m.ShopName).FontSize(big ? 18 : 14).Bold();
                    if (!string.IsNullOrWhiteSpace(m.ShopDetails)) c.Item().Text(m.ShopDetails).FontSize(8).FontColor(Colors.Grey.Darken2);
                });
                r.ConstantItem(big ? 150 : 110).Column(c =>
                {
                    c.Item().AlignLeft().Text(m.Title).FontSize(big ? 15 : 12).Bold();
                    c.Item().AlignLeft().Text($"رقم: {m.Number}").FontSize(8.5f);
                    c.Item().AlignLeft().Text($"التاريخ: {m.Date}").FontSize(8.5f);
                });
            });
            if (m.IsTraining) col.Item().AlignCenter().Text("بيانات تدريب - مش فاتورة حقيقية").Bold().FontColor(Colors.Red.Darken2);
            col.Item().LineHorizontal(1.5f);
            col.Item().Row(r =>
            {
                r.RelativeItem().Text(t => { t.Span(m.PartyLabel + ": "); t.Span(m.Customer).Bold(); });
                r.RelativeItem().AlignLeft().Text(t => { t.Span("نوع الدفع: "); t.Span(m.PaymentType).Bold(); });
            });

            col.Item().Table(t =>
            {
                t.ColumnsDefinition(d =>
                {
                    d.RelativeColumn(5); d.RelativeColumn(1.3f); d.RelativeColumn(1.1f); d.RelativeColumn(1.3f);
                    if (m.ShowDiscountColumn) d.RelativeColumn(1f);
                    d.RelativeColumn(1.6f);
                });
                void H(string s) => t.Cell().Background(Colors.Black).Padding(3).Text(s).FontColor(Colors.White).Bold();
                H("الصنف"); H("الوحدة"); H("الكمية"); H("السعر"); if (m.ShowDiscountColumn) H("خصم"); H("الإجمالي");
                foreach (var l in m.Lines)
                {
                    IContainer Cell() => t.Cell().BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten1).PaddingVertical(3).PaddingHorizontal(2);
                    Cell().Text(l.Name); Cell().Text(l.Unit); Cell().Text(l.Quantity); Cell().Text(l.Price);
                    if (m.ShowDiscountColumn) Cell().Text(l.Discount);
                    Cell().Text(l.Total).Bold();
                }
            });

            col.Item().Row(r =>
            {
                r.RelativeItem().PaddingLeft(8).Border(0.7f).BorderColor(Colors.Grey.Darken1).Padding(6).Text(m.AmountInWords).FontSize(8.5f);
                r.ConstantItem(big ? 190 : 150).Column(c =>
                {
                    void Row(string k, string v, bool bold = false, bool line = false)
                    {
                        var item = line ? c.Item().BorderTop(1).PaddingTop(2) : c.Item();
                        item.Row(rr =>
                        {
                            var kt = rr.RelativeItem().Text(k + ":"); var vt = rr.ConstantItem(70).AlignLeft().Text(v);
                            if (bold) { kt.Bold(); vt.Bold(); }
                        });
                    }
                    foreach (var (k, v, bold, line) in PaymentLines(m)) Row(k, v, bold, line);
                });
            });

            if (!string.IsNullOrWhiteSpace(m.BalanceNote) || !string.IsNullOrWhiteSpace(FooterOf(m)))
            {
                col.Item().BorderTop(0.5f).BorderColor(Colors.Grey.Medium).PaddingTop(3).Row(r =>
                {
                    r.RelativeItem().Text(m.BalanceNote ?? "").FontSize(8).FontColor(Colors.Grey.Darken2);
                    r.RelativeItem().AlignLeft().Text(FooterOf(m)).FontSize(8).FontColor(Colors.Grey.Darken2);
                });
            }
        });
    }

    /// <summary>One order and wording for the payment block on every paper (DEF-91).</summary>
    private static string FooterOf(InvoicePrintModel m) =>
        string.Join(" · ", new[] { m.FooterNote, m.RevisionLabel }.Where(x => !string.IsNullOrWhiteSpace(x)));

    public static IReadOnlyList<(string Label, string Value, bool Bold, bool Line)> PaymentLines(InvoicePrintModel m)
    {
        var rows = new List<(string, string, bool, bool)>
        {
            ("الإجمالي", m.Subtotal, false, false), ("خصم على الفاتورة", m.DiscountAmount, false, false),
        };
        if (!string.IsNullOrWhiteSpace(m.OtherCharges)) rows.Add(("مصاريف إضافية", m.OtherCharges, false, false));   // subtotal - discount + charges = net
        rows.Add(("الصافي", m.Net, true, true));
        if (!string.IsNullOrWhiteSpace(m.Returns) && m.Returns != "0.00") rows.Add(("مرتجعات", m.Returns, false, false));
        if (m.Received is not null) rows.Add(("المستلم", m.Received, false, false));
        if (m.Change is not null) rows.Add(("الباقي للعميل", m.Change, false, false));
        rows.Add(("المدفوع", m.Paid, false, false)); rows.Add(("على الحساب", m.Remaining, true, false));
        return rows;
    }

    private static void Receipt(IContainer root, InvoicePrintModel m)
    {
        root.Column(col =>
        {
            col.Spacing(3);
            col.Item().AlignCenter().Text(m.ShopName).FontSize(11).Bold();
            if (!string.IsNullOrWhiteSpace(m.ShopDetails)) col.Item().AlignCenter().Text(m.ShopDetails).FontSize(7);
            if (m.IsTraining) col.Item().AlignCenter().Text("بيانات تدريب").Bold();
            col.Item().AlignCenter().Text($"{m.Title}  رقم {m.Number}").Bold();
            col.Item().AlignCenter().Text(m.Date).FontSize(7.5f);
            col.Item().Text(t => { t.Span(m.PartyLabel + ": "); t.Span(m.Customer).Bold(); });
            col.Item().LineHorizontal(1);
            foreach (var l in m.Lines)
            {
                col.Item().Column(c =>
                {
                    c.Item().Text(l.Name).Bold();
                    c.Item().Row(r =>
                    {
                        r.RelativeItem().Text($"{l.Quantity} {l.Unit} × {l.Price}");
                        r.ConstantItem(55).AlignLeft().Text(l.Total).Bold();
                    });
                    if (m.ShowDiscountColumn && l.Discount.Trim() is { Length: > 0 } d && d != "-")
                        c.Item().Text($"خصم {d}").FontSize(7);
                });
                col.Item().LineHorizontal(0.3f).LineColor(Colors.Grey.Medium);
            }
            void Row(string k, string v, bool bold = false)
                => col.Item().Row(r =>
                {
                    var a = r.RelativeItem().Text(k); var b = r.ConstantItem(70).AlignLeft().Text(v);
                    if (bold) { a.Bold(); b.Bold(); }
                });
            foreach (var (k, v, bold, _) in PaymentLines(m)) Row(k, v, bold);
            if (!string.IsNullOrWhiteSpace(m.BalanceNote)) col.Item().Text(m.BalanceNote).Bold();
            col.Item().LineHorizontal(1);
            col.Item().Text(m.AmountInWords).FontSize(7.5f);
            if (!string.IsNullOrWhiteSpace(FooterOf(m))) col.Item().AlignCenter().Text(FooterOf(m)).FontSize(7);
        });
    }
}
