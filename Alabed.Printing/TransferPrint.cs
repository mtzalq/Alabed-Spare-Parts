using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Alabed.Printing;

/// <summary>
/// One transferred line as printed: the item, the batch it moved (number and expiry, or "بلا تشغيلة" for an
/// item that does not track expiry), and the quantity with its unit. The batch breakdown is the reason the
/// document exists: a transfer that cannot show which lot left the warehouse has no audit trail.
/// </summary>
public sealed record TransferPrintLine(string Product, string BatchNo, string ExpiryText, string QuantityText, string Unit);

/// <summary>
/// Stage 10.2: what a printed warehouse transfer shows, already formatted as text so paper and preview cannot
/// disagree. The screen builds it from the stored transfer; this project only draws it. A voided transfer prints
/// with its reason instead of pretending to be live paper.
/// </summary>
public sealed record TransferPrintData(
    string? Number,
    string Title,
    string DateText,
    string FromWarehouse,
    string ToWarehouse,
    IReadOnlyList<TransferPrintLine> Lines,
    string ItemsCountText,
    string? Notes,
    bool IsVoided,
    string? VoidReason);

/// <summary>
/// Stage 10.2: the printed transfer. Same shop header as the invoice and the voucher, then where the stock came
/// from and where it went, then every line with its batch number, expiry and quantity.
/// </summary>
public static class TransferPrint
{
    private const float Pt = 72f / 25.4f;

    public static byte[] Pdf(TransferPrintData m, PaperKind paper, string shopName, string shopDetails, string font)
    { QuestPDF.Settings.License = LicenseType.Community; return Build(m, paper, shopName, shopDetails, font).GeneratePdf(); }

    public static IReadOnlyList<byte[]> Pages(TransferPrintData m, PaperKind paper, string shopName, string shopDetails, string font, int dpi = 300)
    {
        QuestPDF.Settings.License = LicenseType.Community;
        return Build(m, paper, shopName, shopDetails, font)
            .GenerateImages(new ImageGenerationSettings { ImageFormat = ImageFormat.Png, RasterDpi = dpi }).ToList();
    }

    public static Document Build(TransferPrintData m, PaperKind paper, string shopName, string shopDetails, string font) => Document.Create(c =>
    {
        c.Page(p =>
        {
            p.Size(paper == PaperKind.A4 ? PageSizes.A4 : PageSizes.A5);
            p.Margin((paper == PaperKind.A5 ? 10f : 12f) * Pt);
            p.DefaultTextStyle(x => x.FontFamily(font).FontSize(paper == PaperKind.A5 ? 9 : 10.5f));
            p.ContentFromRightToLeft();
            p.Content().Element(e => Body(e, m, shopName, shopDetails, paper == PaperKind.A4));
        });
    });

    private static void Body(IContainer root, TransferPrintData m, string shopName, string shopDetails, bool big)
    {
        root.Column(col =>
        {
            col.Spacing(6);
            col.Item().Row(r =>
            {
                r.RelativeItem().Column(c =>
                {
                    c.Item().Text(shopName).FontSize(big ? 18 : 14).Bold();
                    if (!string.IsNullOrWhiteSpace(shopDetails)) c.Item().Text(shopDetails).FontSize(8).FontColor(Colors.Grey.Darken2);
                });
                r.ConstantItem(big ? 170 : 130).Column(c =>
                {
                    c.Item().AlignLeft().Text(m.Title).FontSize(big ? 15 : 12).Bold();
                    c.Item().AlignLeft().Text($"رقم التحويل: {m.Number ?? "-"}").FontSize(8.5f);
                    c.Item().AlignLeft().Text($"التاريخ: {m.DateText}").FontSize(8.5f);
                });
            });

            if (m.IsVoided)
                col.Item().AlignCenter().Text("تحويل ملغي" + (string.IsNullOrWhiteSpace(m.VoidReason) ? "" : $" · {m.VoidReason}")).Bold().FontColor(Colors.Red.Darken2);

            col.Item().LineHorizontal(1.5f);

            col.Item().Row(r =>
            {
                r.RelativeItem().Text(t => { t.Span("من مخزن: "); t.Span(m.FromWarehouse).Bold(); });
                r.RelativeItem().AlignLeft().Text(t => { t.Span("إلى مخزن: "); t.Span(m.ToWarehouse).Bold(); });
            });

            col.Item().PaddingTop(2).Text("الأصناف المنقولة والتشغيلات:").Bold().FontSize(9);
            col.Item().Table(t =>
            {
                t.ColumnsDefinition(d =>
                {
                    d.RelativeColumn(3.4f);   // الصنف
                    d.RelativeColumn(2.1f);   // التشغيلة
                    d.RelativeColumn(1.8f);   // الصلاحية
                    d.RelativeColumn(1.1f);   // الكمية
                    d.RelativeColumn(1.3f);   // الوحدة
                });
                t.Header(h =>
                {
                    void H(string s) => h.Cell().Background(Colors.Grey.Darken3).PaddingVertical(3).PaddingHorizontal(3).Text(s).FontColor(Colors.White).FontSize(8.5f);
                    H("الصنف"); H("التشغيلة"); H("الصلاحية"); H("الكمية"); H("الوحدة");
                });
                foreach (var line in m.Lines)
                {
                    IContainer Cell() => t.Cell().BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten1).PaddingVertical(3).PaddingHorizontal(3);
                    Cell().Text(line.Product);
                    Cell().Text(line.BatchNo);
                    Cell().Text(line.ExpiryText);
                    Cell().Text(line.QuantityText);
                    Cell().Text(line.Unit);
                }
            });

            col.Item().Text(t => { t.Span("عدد الأصناف: "); t.Span(m.ItemsCountText).Bold(); });

            if (!string.IsNullOrWhiteSpace(m.Notes))
                col.Item().Text(t => { t.Span("ملاحظات: "); t.Span(m.Notes); });

            col.Item().PaddingTop(10).AlignCenter().Text("توقيع المستلم: ..............................").FontSize(9);
        });
    }
}
