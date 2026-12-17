using Alabed.Domain.Common;
using Alabed.Presentation.Core.Common;
using Alabed.Presentation.Core.StockCount;
using Shouldly;
using Xunit;

public class AppFormatTests
{
    [Fact]
    public void Dates_and_times_use_one_format_with_latin_digits()
    {
        var t = new DateTime(2026, 11, 29, 14, 5, 0);
        AppFormat.Date(t).ShouldBe("29/11/2026");
        AppFormat.Date(new DateOnly(2026, 1, 5)).ShouldBe("05/01/2026");
        AppFormat.Time(t).ShouldBe("2:05 م");
        AppFormat.DateTime_(t).ShouldBe("29/11/2026 2:05 م");
        AppFormat.Stamp(t).ShouldEndWith("29/11/2026 2:05 م");
        AppFormat.Stamp(t).ShouldNotContain("٢");
        AppFormat.LatinDigits("٢٠٢٦/١١/٢٩").ShouldBe("2026/11/29");
    }

    [Fact]
    public void Export_names_are_descriptive_arabic_with_latin_digits_and_safe_for_windows()
    {
        var stamp = new DateTime(2026, 11, 29, 14, 30, 0);
        ExportLocations.FileName("كشف حساب أحمد محمد", stamp, "xlsx").ShouldBe("كشف حساب أحمد محمد 2026-11-29 2-30 م.xlsx");
        ExportLocations.FileName("تقرير 27/11/2026: ملخص؟", stamp, ".pdf").ShouldBe("تقرير 27-11-2026- ملخص؟ 2026-11-29 2-30 م.pdf");
        ExportLocations.FileName("كشف ٢٠٢٦", stamp, "csv").ShouldContain("2026");
        ExportLocations.FileName("  ", stamp, "csv").ShouldStartWith("تقرير ");
        var app = Path.Combine(Path.GetTempPath(), "rwapp-" + Guid.NewGuid().ToString("N"));
        var docs = Path.Combine(Path.GetTempPath(), "rwdoc-" + Guid.NewGuid().ToString("N"));
        try
        {
            ExportLocations.Root(app, docs).ShouldBe(app);                       // app folder is writable: exports stay next to the exe
            var p = ExportLocations.DefaultPath(app, ExportKind.Items, "الأصناف", stamp, "xlsx");
            Directory.Exists(Path.GetDirectoryName(p)).ShouldBeTrue();
            p.ShouldStartWith(Path.Combine(app, "الأصناف"));
            var blocker = Path.Combine(Path.GetTempPath(), "rwblock-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(blocker, "file, not a folder");                   // cannot create a folder under a file: not writable
            try { ExportLocations.Root(Path.Combine(blocker, "x"), docs).ShouldBe(Path.Combine(docs, "العابد لقطع الغيار")); }
            finally { File.Delete(blocker); }
        }
        finally { foreach (var d in new[] { app, docs }) if (Directory.Exists(d)) Directory.Delete(d, true); }
    }
}

public class StocktakeNegativeBookTests
{
    [Fact]
    public void A_negative_book_row_counts_as_a_surplus_to_fix_and_no_negative_status_exists()
    {
        // no-negative-stock rule: the "رصيد سالب" status is gone; an old negative book is fixed by counting up.
        var neg = new CountLine(Guid.NewGuid(), "زيت موتور", "قطعة", Quantity.FromUnits(-12), Quantity.FromUnits(1));
        neg.DifferenceQty.ToUnits().ShouldBe(13m);
        neg.StatusText.ShouldBe("زيادة");
        var ok = new CountLine(Guid.NewGuid(), "بلية", "قطعة", Quantity.FromUnits(10), Quantity.FromUnits(12));
        ok.StatusText.ShouldBe("زيادة");
        var short_ = new CountLine(Guid.NewGuid(), "بلية", "قطعة", Quantity.FromUnits(10), Quantity.FromUnits(8));
        short_.StatusText.ShouldBe("عجز");
    }
}
