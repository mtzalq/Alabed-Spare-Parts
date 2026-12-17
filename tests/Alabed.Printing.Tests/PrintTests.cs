using Alabed.Printing;
using Shouldly;
using Xunit;

public class TafqeetTests
{
    [Theory]
    [InlineData(125050, "فقط وقدره: ألف ومائتان وخمسون جنيها مصريا وخمسون قرشا لا غير")] // T-PRN-09a
    [InlineData(100, "فقط وقدره: جنيه مصري واحد لا غير")]
    [InlineData(200, "فقط وقدره: جنيهان مصريان لا غير")]
    [InlineData(500, "فقط وقدره: خمسة جنيهات مصرية لا غير")]
    [InlineData(1100, "فقط وقدره: أحد عشر جنيها مصريا لا غير")]
    [InlineData(5, "فقط وقدره: خمسة قروش لا غير")]
    [InlineData(210000, "فقط وقدره: ألفان ومائة جنيه مصري لا غير")]
    [InlineData(0, "فقط وقدره: صفر جنيه مصري لا غير")]
    [InlineData(10100, "فقط وقدره: مائة وواحد جنيها مصريا لا غير")]
    [InlineData(11000, "فقط وقدره: مائة وعشرة جنيهات مصرية لا غير")]
    [InlineData(11100, "فقط وقدره: مائة وأحد عشر جنيها مصريا لا غير")]
    [InlineData(20000, "فقط وقدره: مائتا جنيه مصري لا غير")]
    [InlineData(100000, "فقط وقدره: ألف جنيه مصري لا غير")]
    [InlineData(110000, "فقط وقدره: ألف ومائة جنيه مصري لا غير")]
    [InlineData(10000000, "فقط وقدره: مائة ألف جنيه مصري لا غير")]
    public void Amounts(long piastres, string expected) => Tafqeet.Amount(piastres).ShouldBe(expected);

    [Fact] public void Custom_currency_name_replaces_the_wording() =>
        Tafqeet.Amount(100050, CurrencyWording.FromName("دينار", "فلس")).ShouldBe("فقط وقدره: ألف دينار وخمسون فلس لا غير");

    [Theory]
    [InlineData(21, "واحد وعشرون")] [InlineData(112, "مائة واثنا عشر")] [InlineData(2_000_000, "مليونان")]
    [InlineData(3_005_000, "ثلاثة ملايين وخمسة آلاف")] [InlineData(200_000, "مائتا ألف")]
    public void Words(long n, string expected) => Tafqeet.Words(n).ShouldBe(expected);
}

public class DocumentTests
{
    static string? FontFile => new[] { "/usr/share/fonts/truetype/noto/NotoNaskhArabic-Regular.ttf", "/usr/share/fonts/truetype/noto/NotoNaskhArabic-Bold.ttf" }.FirstOrDefault(File.Exists);
    static string F(long piastres) => (piastres / 100).ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + "." + (piastres % 100).ToString("00");
    /// <summary>Sample data is computed, never typed, so the render adds up: qty x price, line discount, invoice discount, paid, remaining, words.</summary>
    internal static InvoicePrintModel Model(int lines = 3, bool discount = true)
    {
        (long qty, long price, int pct)[] kinds = [(12, 6850, 0), (4, 15000, 0), (2, 10000, 10)];
        string[] names = ["بلية 6204", "طقم فرامل أمامي توك توك", "زيت موتور 20W50 لتر", "كتينة موتوسيكل 428"];
        var rows = new List<PrintLine>(); long subtotal = 0;
        for (var i = 0; i < lines; i++)
        {
            var (q, pr, pct) = kinds[i % 3];
            var gross = q * pr; var total = gross - gross * pct / 100;
            subtotal += total;
            rows.Add(new PrintLine(names[i % names.Length], "قطعة", q.ToString(), F(pr), pct > 0 ? pct + "%" : "-", F(total)));
        }
        long invDiscount = Math.Min(200, subtotal), net = subtotal - invDiscount, paid = Math.Min(100000, net), remaining = net - paid;
        return new InvoicePrintModel(
            "العابد لقطع الغيار لقطع غيار التوك توك والموتوسيكلات", "ملاوي، المنيا · 0100 000 0000 (رقم تجريبي)", "فاتورة بيع", "1042", "27/11/2026",
            "ورشة التوك توك الحديثة", remaining > 0 ? "آجل جزئي" : "نقدي",
            rows, F(subtotal), F(invDiscount), F(net), F(paid), F(remaining), Tafqeet.Amount(net),
            F(paid), "0.00", "الرصيد السابق: " + F(225000) + " مدين\nالرصيد بعد الفاتورة: " + F(225000 + remaining) + " مدين", null, discount);
    }

    [Fact] public void Printed_total_equals_the_sum_of_the_printed_rows()
    {
        static long P(string t) => (long)Math.Round(decimal.Parse(t.Replace(",", ""), System.Globalization.CultureInfo.InvariantCulture) * 100);
        foreach (var n in new[] { 1, 3, 7, 20 })
        {
            var m = Model(n);
            m.Lines.Sum(l => P(l.Total)).ShouldBe(P(m.Subtotal));
            (P(m.Subtotal) - P(m.DiscountAmount)).ShouldBe(P(m.Net));
            (P(m.Paid) + P(m.Remaining)).ShouldBe(P(m.Net));
            m.AmountInWords.ShouldBe(Tafqeet.Amount(P(m.Net)));
        }
    }

    [Fact] public void Payment_block_uses_one_order_and_wording()
    {
        InvoicePrint.PaymentLines(Model()).Select(x => x.Label).ToArray()
            .ShouldBe(["الإجمالي", "خصم على الفاتورة", "الصافي", "المستلم", "الباقي للعميل", "المدفوع", "على الحساب"]);
        InvoicePrint.PaymentLines(Model() with { Received = null, Change = null }).Select(x => x.Label).ToArray()
            .ShouldBe(["الإجمالي", "خصم على الفاتورة", "الصافي", "المدفوع", "على الحساب"]);
    }

    [Fact] public void Sample_totals_add_up()
    {
        var m = Model(3);
        m.Subtotal.ShouldBe("1,602.00"); m.Net.ShouldBe("1,600.00"); m.Remaining.ShouldBe("600.00");
        m.AmountInWords.ShouldBe(Tafqeet.Amount(160000));
    }

    [Fact] public void Footer_does_not_carry_a_paper_label_and_the_receipt_shows_the_balance_line()
    {
        var m = Model();
        m.FooterNote.ShouldBeNull(); m.BalanceNote!.ShouldContain("الرصيد بعد الفاتورة");
    }

    static void Reg() { using var s = File.OpenRead(FontFile!); InvoicePrint.RegisterFont(s); using var b = File.OpenRead("/usr/share/fonts/truetype/noto/NotoNaskhArabic-Bold.ttf"); InvoicePrint.RegisterFont(b); }

    [Theory]
    [InlineData(PaperKind.A5, 148, 210)] [InlineData(PaperKind.A4, 210, 297)]
    public void Sheet_paper_has_the_right_page_ratio_and_one_page(PaperKind k, double w, double h)
    {
        if (FontFile is null) return; Reg();
        var pages = InvoicePrint.Pages(Model(), k, "Noto Naskh Arabic", 100);
        pages.Count.ShouldBe(1);
        var (pw, ph) = PngSize(pages[0]);
        (pw / (double)ph).ShouldBe(w / h, 0.01);
    }

    [Fact] public void Receipt_is_one_continuous_80mm_wide_page_that_grows_with_lines()
    {
        if (FontFile is null) return; Reg();
        var a = InvoicePrint.Pages(Model(3), PaperKind.Receipt80, "Noto Naskh Arabic", 203);
        var b = InvoicePrint.Pages(Model(20), PaperKind.Receipt80, "Noto Naskh Arabic", 203);
        a.Count.ShouldBe(1); b.Count.ShouldBe(1);
        ((double)PngSize(a[0]).w).ShouldBe(80 / 25.4 * 203, 3);
        PngSize(b[0]).h.ShouldBeGreaterThan(PngSize(a[0]).h);
    }

    [Fact] public void Pdf_is_produced_from_the_same_document()
    {
        if (FontFile is null) return; Reg();
        var pdf = InvoicePrint.Pdf(Model(), PaperKind.A5, "Noto Naskh Arabic");
        System.Text.Encoding.ASCII.GetString(pdf, 0, 4).ShouldBe("%PDF");
    }

    static string? PdfText(byte[] pdf)
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"rw-parity-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(tmp, pdf);
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo("pdftotext", $"\"{tmp}\" -") { RedirectStandardOutput = true, UseShellExecute = false };
            using var pr = System.Diagnostics.Process.Start(psi)!; var text = pr.StandardOutput.ReadToEnd(); pr.WaitForExit(); return text;
        }
        catch (System.ComponentModel.Win32Exception) { return null; }   // no pdftotext on this machine: skipped
        finally { File.Delete(tmp); }
    }

    [Fact] public void Same_invoice_shows_the_same_numbers_on_A4_A5_and_80mm_PDF()   // T-PRN-04b
    {
        if (FontFile is null) return; Reg();
        var m = Model();
        var must = new List<string> { m.Number, m.Subtotal, m.Net, m.Paid, m.Remaining };
        must.AddRange(m.Lines.Select(l => l.Total));
        must.AddRange(m.Lines.Select(l => l.Price));
        foreach (var paper in new[] { PaperKind.A4, PaperKind.A5, PaperKind.Receipt80 })
        {
            var text = PdfText(InvoicePrint.Pdf(m, paper, "Noto Naskh Arabic"));
            if (text is null) return;
            foreach (var n in must) text.ShouldContain(n, customMessage: $"{paper} is missing {n}");
        }
    }

    [Fact] public void Hiding_the_discount_column_still_prints()
    {
        if (FontFile is null) return; Reg();
        InvoicePrint.Pages(Model(discount: false), PaperKind.A5, "Noto Naskh Arabic", 100).Count.ShouldBe(1);
    }

    [Fact] public void Writes_preview_images_when_asked()
    {
        var dir = Environment.GetEnvironmentVariable("ALABED_PRINT_OUT");
        if (FontFile is null || dir is null) return; Reg(); Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "a5.png"), InvoicePrint.Pages(Model(), PaperKind.A5, "Noto Naskh Arabic", 110)[0]);
        File.WriteAllBytes(Path.Combine(dir, "r80.png"), InvoicePrint.Pages(Model(), PaperKind.Receipt80, "Noto Naskh Arabic", 203)[0]);
    }

    [Fact] public void Revision_label_is_printed_in_the_footer_after_the_cancel_note_and_alone_when_there_is_none()
    {
        var footer = typeof(InvoicePrint).GetMethod("FooterOf", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        string F(InvoicePrintModel m) => (string)footer.Invoke(null, [m])!;
        var none = PurchaseModel(false);
        F(none).ShouldBe("");
        F(none with { RevisionLabel = "معدّلة · تعديل 2" }).ShouldBe("معدّلة · تعديل 2");
        F(PurchaseModel(true) with { RevisionLabel = "معدّلة · تعديل 1" }).ShouldBe("فاتورة ملغية · فاتورة غلط · معدّلة · تعديل 1");
    }

    static InvoicePrintModel PurchaseModel(bool canceled)
    {
        // lines 90.00 (10% off) + 60.00 = 150.00, header discount 10.00, extra charges 7.00 -> net 147.00, paid 47.00, remaining 100.00
        var lines = new List<PrintLine> { new("بلية 6204", "قطعة", "10", "10.00", "10%", "90.00"), new("كتينة 428", "قطعة", "5", "12.00", "-", "60.00") };
        return new InvoicePrintModel("العابد لقطع الغيار", "ملاوي، المنيا", canceled ? "فاتورة شراء ملغية" : "فاتورة شراء", "55", "27/11/2026", "مورد الاختبار", "آجل جزئي",
            lines, "150.00", "10.00", "147.00", "47.00", "100.00", Tafqeet.Amount(14700),
            FooterNote: canceled ? "فاتورة ملغية · فاتورة غلط" : null, OtherCharges: "7.00", PartyLabel: "المورد");
    }

    [Fact] public void Purchase_block_shows_additional_charges_between_discount_and_net_and_sales_is_unchanged()
    {
        InvoicePrint.PaymentLines(PurchaseModel(false)).Select(x => x.Label).ToArray()
            .ShouldBe(["الإجمالي", "خصم على الفاتورة", "مصاريف إضافية", "الصافي", "المدفوع", "على الحساب"]);
        InvoicePrint.PaymentLines(Model()).Select(x => x.Label).ShouldNotContain("مصاريف إضافية");   // sales: no row
        static long P(string t) => (long)Math.Round(decimal.Parse(t, System.Globalization.CultureInfo.InvariantCulture) * 100);
        var m = PurchaseModel(true);
        (P(m.Subtotal) - P(m.DiscountAmount) + P(m.OtherCharges!)).ShouldBe(P(m.Net));   // the printed rows explain the total
        (P(m.Paid) + P(m.Remaining)).ShouldBe(P(m.Net));
    }

    [Fact] public void Purchase_with_charges_renders_on_every_paper_and_writes_proof_images_when_asked()
    {
        if (FontFile is null) return; Reg();
        var dir = Environment.GetEnvironmentVariable("ALABED_PRINT_OUT");
        foreach (var canceled in new[] { false, true })
            foreach (var k in new[] { PaperKind.A5, PaperKind.A4, PaperKind.Receipt80 })
            {
                var pages = InvoicePrint.Pages(PurchaseModel(canceled), k, "Noto Naskh Arabic", k == PaperKind.Receipt80 ? 203 : 110);
                pages.Count.ShouldBe(1);
                if (dir is null) continue; Directory.CreateDirectory(dir);
                File.WriteAllBytes(Path.Combine(dir, $"purchase-{(canceled ? "canceled" : "live")}-{k}.png"), pages[0]);
            }
    }

    static (int w, int h) PngSize(byte[] png) => (System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)), System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)));
}

public class ShortcutSheetPrintTests
{
    [Fact] public void Sheet_renders_one_page_without_a_registered_font_crash()
    {
        var f = "/usr/share/fonts/truetype/noto/NotoNaskhArabic-Regular.ttf";
        if (!File.Exists(f)) return;   // no Arabic font on this machine: nothing to render with
        using (var s = File.OpenRead(f)) InvoicePrint.RegisterFont(s);
        var rows = new List<(string, string)> { ("F9", "حفظ وترحيل"), ("Ctrl+F", "بحث سريع") };
        Alabed.Printing.ShortcutSheetPrint.Pages(rows, "محل", "Noto Naskh Arabic", 100).Count.ShouldBe(1);
    }
}
