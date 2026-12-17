using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Alabed.Printing;

/// <summary>One A4 page: the keyboard shortcut sheet (F1). Rows come from the canonical key table, never typed here.</summary>
public static class ShortcutSheetPrint
{
    private const float Pt = 72f / 25.4f;

    public static Document Build(IReadOnlyList<(string Key, string Title)> rows, string shopName, string font) => Document.Create(c =>
    {
        c.Page(p =>
        {
            p.Size(PageSizes.A4); p.Margin(15 * Pt);
            p.DefaultTextStyle(x => x.FontFamily(font).FontSize(11));
            p.ContentFromRightToLeft();
            p.Header().Column(h =>
            {
                if (!string.IsNullOrWhiteSpace(shopName)) h.Item().Text(shopName).FontSize(12).FontColor(Colors.Grey.Darken2);
                h.Item().Text("ورقة اختصارات لوحة المفاتيح").FontSize(18).Bold();
                h.Item().PaddingBottom(6).LineHorizontal(1.2f);
            });
            p.Content().Table(t =>
            {
                t.ColumnsDefinition(cd => { cd.ConstantColumn(34 * Pt); cd.RelativeColumn(); });
                foreach (var (key, title) in rows)
                {
                    t.Cell().BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten1).PaddingVertical(4).Text(key).Bold();
                    t.Cell().BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten1).PaddingVertical(4).Text(title);
                }
            });
        });
    });

    public static byte[] Pdf(IReadOnlyList<(string Key, string Title)> rows, string shopName, string font)
    { QuestPDF.Settings.License = LicenseType.Community; return Build(rows, shopName, font).GeneratePdf(); }

    public static IReadOnlyList<byte[]> Pages(IReadOnlyList<(string Key, string Title)> rows, string shopName, string font, int dpi = 300)
    {
        QuestPDF.Settings.License = LicenseType.Community;
        return Build(rows, shopName, font).GenerateImages(new QuestPDF.Infrastructure.ImageGenerationSettings { ImageFormat = QuestPDF.Infrastructure.ImageFormat.Png, RasterDpi = dpi }).ToList();
    }
}
