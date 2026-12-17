using Alabed.Printing;
using Shouldly;
using Xunit;

namespace Alabed.Printing.Tests;

/// <summary>
/// 11.2: a voucher the customer walks out with. It must carry the shop's own name and phone, the amount in
/// digits and in words that agree to the piastre on the same page, and - when it was voided - a bar that says
/// so with the reason. A deliberately long shop name proves nothing is clipped.
/// </summary>
public class VoucherPrintTests
{
    static string? FontFile => new[] { "/usr/share/fonts/truetype/noto/NotoNaskhArabic-Regular.ttf", "/usr/share/fonts/truetype/noto/NotoNaskhArabic-Bold.ttf" }.FirstOrDefault(File.Exists);

    const string LongShopName = "مؤسسة العابد لقطع غيار التوك توك والموتوسيكلات والدراجات النارية بالمنيا";

    static VoucherPrintModel Model(string amount = "1,250.00", bool voided = false) => new(
        LongShopName, "0100 000 0000", "سند قبض", "37",
        "10/12/2026", "2:30 م", "العميل", "ورشة التوك توك الحديثة",
        amount, VoucherPrint.WordsFor(amount), "نقدي",
        Notes: "دفعة على الحساب",
        SourceNote: "من فاتورة 1042",
        BalanceNote: "الرصيد بعد السند: 3,750.00 مدين",
        PrintedAt: "10/12/2026 12:40",
        IsVoided: voided, VoidReason: voided ? "السند اتسجل مرتين بالغلط" : null,
        VoidedAt: voided ? "10/12/2026 1:15 م" : null);

    [Theory]
    [InlineData("1,250.00", 125000)]
    [InlineData("9,999.96", 999996)]
    [InlineData("10,000.00", 1000000)]
    [InlineData("0.50", 50)]
    [InlineData("100.00", 10000)]
    public void the_words_are_the_tafqit_of_exactly_the_printed_digits(string amount, long piastres)
    {
        VoucherPrint.WordsFor(amount).ShouldBe(Tafqeet.Amount(piastres));
        Model(amount).AmountInWords.ShouldBe(VoucherPrint.WordsFor(Model(amount).Amount));
    }

    [Fact]
    public void a_live_voucher_prints_no_void_bar_and_a_voided_one_carries_its_reason()
    {
        VoucherPrint.VoidBanner(Model()).ShouldBeNull();
        var banner = VoucherPrint.VoidBanner(Model(voided: true));
        banner.ShouldNotBeNull();
        banner!.ShouldContain("سند ملغي");
        banner.ShouldContain("السند اتسجل مرتين بالغلط");
        banner.ShouldContain("10/12/2026 1:15 م");
    }

    [Fact]
    public void the_header_carries_the_full_shop_name_its_phone_and_the_number()
    {
        var lines = VoucherPrint.HeaderLines(Model());
        lines[0].ShouldBe(LongShopName);
        lines[0].Length.ShouldBeGreaterThan(60);
        lines[1].ShouldBe("\u20660100 000 0000\u2069");   // digit groups never reverse
        lines[2].ShouldBe("سند قبض");
        lines[3].ShouldBe("رقم: 37");
        // The date is one left-to-right run so it never prints reversed inside the Arabic line.
        lines[4].ShouldBe("التاريخ: \u206610/12/2026\u2069");
        lines[5].ShouldBe("الوقت: 2:30 م");
    }

    [Fact]
    public void an_unnumbered_voucher_prints_a_hyphen_never_an_invented_number()
    {
        var m = Model() with { Number = "" };
        VoucherPrint.HeaderLines(m)[3].ShouldBe("رقم: -");
    }

    [Fact]
    public void the_body_carries_the_party_the_method_the_amount_and_the_balance()
    {
        var rows = VoucherPrint.BodyLines(Model());
        rows.Select(r => r.Label).ShouldBe(["العميل", "طريقة الدفع", "المبلغ", "المصدر", "ملاحظات"]);
        rows[0].Value.ShouldBe("ورشة التوك توك الحديثة");
        rows[1].Value.ShouldBe("نقدي");
        rows[2].Value.ShouldBe("\u20661,250.00\u2069");
        rows[3].Value.ShouldBe("من فاتورة 1042");
    }

    [Fact]
    public void a_voucher_that_settled_invoices_prints_a_row_per_invoice_and_their_total()
    {
        var m = Model() with
        {
            AllocatedTo =
            [
                new VoucherAllocationRow("1042", "01/12/2026", 100000),
                new VoucherAllocationRow(null, "03/12/2026", 25000),
            ],
            UnallocatedPiastres = 0,
        };

        VoucherPrint.AllocationRows(m).ShouldBe(new[]
        {
            ("1042", "01/12/2026", "1000.00"),
            ("-", "03/12/2026", "250.00"),      // an unnumbered invoice prints a hyphen, never an invented number
        });
        VoucherPrint.AllocationTotalText(m).ShouldBe("إجمالي الموزع: 1250.00");
        VoucherPrint.UnallocatedLine(m).ShouldBeNull();          // the whole voucher went to the invoices
    }

    [Fact]
    public void a_voucher_on_account_prints_no_distribution_section_at_all()
    {
        var m = Model() with { AllocatedTo = [], UnallocatedPiastres = 125000 };

        VoucherPrint.AllocationRows(m).ShouldBeEmpty();
        VoucherPrint.AllocationTotalText(m).ShouldBeNull();      // no empty section on the sheet
        VoucherPrint.UnallocatedLine(m).ShouldBeNull();
    }

    [Fact]
    public void a_partly_distributed_voucher_says_what_is_still_on_account()
    {
        var m = Model() with
        {
            AllocatedTo = [new VoucherAllocationRow("1042", "01/12/2026", 60000)],
            UnallocatedPiastres = 65000,
        };

        VoucherPrint.AllocationTotalText(m).ShouldBe("إجمالي الموزع: 600.00");
        VoucherPrint.UnallocatedLine(m).ShouldBe("غير موزع (على الحساب): 650.00");
    }

    [Fact]
    public void a_voucher_distributed_over_more_than_one_invoice_prints_no_source_line()
    {
        // "المصدر: من فاتورة 1042" over a table listing 1042 and 1043 is a contradiction on the customer's sheet.
        var m = Model() with
        {
            AllocatedTo =
            [
                new VoucherAllocationRow("1042", "01/12/2026", 100000),
                new VoucherAllocationRow("1043", "03/12/2026", 25000),
            ],
        };

        VoucherPrint.SourceNoteText(m).ShouldBeNull();
        VoucherPrint.BodyLines(m).Select(r => r.Label).ShouldBe(["العميل", "طريقة الدفع", "المبلغ", "ملاحظات"]);
    }

    [Fact]
    public void a_voucher_settling_one_invoice_keeps_its_source_line()
    {
        var one = Model() with { AllocatedTo = [new VoucherAllocationRow("1042", "01/12/2026", 125000)] };
        VoucherPrint.SourceNoteText(one).ShouldBe("من فاتورة 1042");
        VoucherPrint.BodyLines(one).ShouldContain(("المصدر", "من فاتورة 1042"));

        // An unallocated voucher (the shortcut voucher taken from an invoice) keeps it too.
        var onAccount = Model() with { AllocatedTo = [] };
        VoucherPrint.SourceNoteText(onAccount).ShouldBe("من فاتورة 1042");
    }

    [Fact]
    public void the_distribution_section_renders_on_the_same_single_A5_page()
    {
        if (FontFile is null) return;
        using (var s = File.OpenRead(FontFile)) VoucherPrint.RegisterFont(s);

        var m = Model() with
        {
            AllocatedTo =
            [
                new VoucherAllocationRow("1042", "01/12/2026", 100000),
                new VoucherAllocationRow("1043", "03/12/2026", 25000),
            ],
        };
        var pages = VoucherPrint.Pages(m, PaperKind.A5, "Noto Naskh Arabic", 150);
        pages.Count.ShouldBe(1);
        File.WriteAllBytes(Path.Combine(Path.GetTempPath(), "voucher-allocations-preview.png"), pages[0]);
    }

    [Fact]
    public void it_renders_one_A5_page_and_a_pdf()
    {
        if (FontFile is null) return;
        using (var s = File.OpenRead(FontFile)) VoucherPrint.RegisterFont(s);

        var pages = VoucherPrint.Pages(Model(), PaperKind.A5, "Noto Naskh Arabic", 150);
        pages.Count.ShouldBe(1);
        var (w, h) = PngSize(pages[0]);
        h.ShouldBeGreaterThan(w);                     // A5 portrait
        System.Text.Encoding.ASCII.GetString(VoucherPrint.Pdf(Model(), PaperKind.A5, "Noto Naskh Arabic"), 0, 4).ShouldBe("%PDF");

        // Visual proof for the reviewer: the live voucher and the voided one, as they actually render.
        File.WriteAllBytes(Path.Combine(Path.GetTempPath(), "voucher-preview.png"), pages[0]);
        File.WriteAllBytes(Path.Combine(Path.GetTempPath(), "voucher-void-preview.png"),
            VoucherPrint.Pages(Model(voided: true), PaperKind.A5, "Noto Naskh Arabic", 150)[0]);
    }

    static (int w, int h) PngSize(byte[] png) =>
        (System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4)),
         System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4)));
}
