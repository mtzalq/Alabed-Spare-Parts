using Alabed.Printing;
using Shouldly;
using Xunit;

namespace Alabed.Printing.Tests;

/// <summary>
/// The print-time line and the page counter are the two places a left-to-right run sits inside an Arabic line,
/// and they live in two different sheets. These pins keep both on one function: the report header and the voucher
/// footer must render the identical string for the identical timestamp, and the two isolate characters must stay
/// public, because a live page counter cannot be wrapped in a single string and is bracketed character by character.
/// </summary>
public class BidiContractProbesTests
{
    [Fact]
    public void the_report_header_and_the_voucher_footer_render_one_and_the_same_print_time_line()
    {
        const string stamp = "10/12/2026 12:40";
        var voucher = new VoucherPrintModel("المحل", "", "سند قبض", "37", "10/12/2026", "2:30 م",
            "العميل", "ورشة التوك توك", "100.00", "", "نقدي", PrintedAt: stamp);
        var report = new TablePrintModel("تقرير", "", [new TablePrintColumn("الصنف")],
            Array.Empty<IReadOnlyList<string>>(),
            Header: new TablePrintHeader("المحل", "", "تقرير", "01/12/2026 - 30/12/2026", null, stamp));

        var footer = VoucherPrint.FooterText(voucher);
        var header = TablePrint.HeaderLines(report)[^1];

        footer.ShouldBe(header);
        footer.ShouldBe("طُبع في: " + Bidi.Lri + stamp + Bidi.Pdi);
        footer.Count(c => c == Bidi.Lri).ShouldBe(1);
        footer.Count(c => c == Bidi.Pdi).ShouldBe(1);
    }

    [Fact]
    public void the_page_counter_can_be_bracketed_by_a_caller_so_the_isolate_characters_are_public()
    {
        Bidi.Lri.ShouldBe('\u2066');
        Bidi.Pdi.ShouldBe('\u2069');
        var bracketed = Bidi.Lri.ToString() + "1" + Bidi.Pdi + " من " + Bidi.Lri + "4" + Bidi.Pdi;
        TablePrint.FooterText(1, 4).ShouldBe("صفحة " + bracketed);
    }
}
