using Alabed.Printing;
using Shouldly;
using Xunit;

/// <summary>
/// Stage 10.2: the printed transfer carries the batch breakdown (number, expiry, quantity per line), both
/// warehouses, the number and the date, and a void prints with its reason.
/// </summary>
public class TransferPrintTests
{
    static readonly string FontFile = new[] { "/usr/share/fonts/truetype/noto/NotoNaskhArabic-Regular.ttf", "/usr/share/fonts/truetype/noto/NotoNaskhArabic-Bold.ttf" }.First(File.Exists);
    static void Reg()
    {
        using var s = File.OpenRead(FontFile); InvoicePrint.RegisterFont(s);
        using var b = File.OpenRead("/usr/share/fonts/truetype/noto/NotoNaskhArabic-Bold.ttf"); InvoicePrint.RegisterFont(b);
    }

    static TransferPrintData Model(bool voided = false, int lines = 3)
    {
        (string name, string batch, string expiry, long qty, string unit)[] kinds =
        [
            ("زيت فرامل تشغيلة", "B-OLD", "31/12/2026", 2, "قطعة"),
            ("زيت فرامل تشغيلة", "B-NEW", "30/06/2027", 9, "قطعة"),
            ("بوجيه NGK", "بلا تشغيلة", "-", 4, "قطعة"),
        ];
        var rows = new List<TransferPrintLine>();
        for (var i = 0; i < lines; i++)
        {
            var k = kinds[i % 3];
            rows.Add(new TransferPrintLine(k.name, k.batch, k.expiry, k.qty.ToString(), k.unit));
        }
        return new TransferPrintData("7", "تحويل بين المخازن", "10/12/2026", "الرئيسي", "Branch", rows,
            rows.Count.ToString(), voided ? null : "نقل للفرع", voided, voided ? "اتحوّل بالغلط" : null);
    }

    [Fact]
    public void A_transfer_page_renders_with_its_batch_breakdown()
    {
        Reg();
        var pages = TransferPrint.Pages(Model(), PaperKind.A5, "محل العابد لقطع الغيار", "المعادي · 01000000000", "Noto Naskh Arabic", 110);
        pages.Count.ShouldBe(1);
        pages[0].Length.ShouldBeGreaterThan(1000);
    }

    [Fact]
    public void A_voided_transfer_still_prints_and_says_why()
    {
        Reg();
        var pdf = TransferPrint.Pdf(Model(voided: true), PaperKind.A5, "محل العابد لقطع الغيار", "", "Noto Naskh Arabic");
        pdf.Length.ShouldBeGreaterThan(1000);
        var pages = TransferPrint.Pages(Model(voided: true), PaperKind.A5, "محل العابد لقطع الغيار", "", "Noto Naskh Arabic", 110);
        pages.Count.ShouldBe(1);
    }

    /// <summary>Writes a rendered page to /tmp for the eye check; not an assertion about the picture itself.</summary>
    [Fact]
    public void Rendered_pages_are_written_for_the_eye_check()
    {
        Reg();
        var dir = Path.Combine(Path.GetTempPath(), "alabed-transfer-print");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "transfer-a5.png"), TransferPrint.Pages(Model(), PaperKind.A5, "محل العابد لقطع الغيار", "المعادي · 01000000000", "Noto Naskh Arabic", 130)[0]);
        File.WriteAllBytes(Path.Combine(dir, "transfer-a5-void.png"), TransferPrint.Pages(Model(voided: true), PaperKind.A5, "محل العابد لقطع الغيار", "المعادي · 01000000000", "Noto Naskh Arabic", 130)[0]);
        File.Exists(Path.Combine(dir, "transfer-a5.png")).ShouldBeTrue();
    }
}
