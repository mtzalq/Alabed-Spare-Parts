using Microsoft.Extensions.DependencyInjection;
using Alabed.Application;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Alabed.Grid;
using Alabed.Presentation.Core.Reports;
using Alabed.Presentation.Core.Sales;
using Shouldly;
using Xunit;

public class ArabicInputTests
{
    [Theory]
    [InlineData("٣", 3, 3000)]
    [InlineData("٢٫٥", 3, 2500)]
    [InlineData("2,5", 3, 2500)]
    [InlineData("١٢٣٫٤٥٦", 3, 123456)]
    [InlineData("۱۲", 2, 1200)]
    [InlineData("١٬٠٠٠٫٥٠", 2, 100050)]
    [InlineData("1,000.50", 2, 100050)]
    [InlineData(" 99.99 ", 2, 9999)]
    public void ScaledNumber_accepts_arabic_digits_and_separators(string text, int scale, long expected)
    {
        ScaledNumber.TryParse(text, scale, out var v).ShouldBeTrue();
        v.ShouldBe(expected);
    }

    [Theory]
    [InlineData("")] [InlineData("abc")] [InlineData("١٢٣٫٤٥٦٧")] [InlineData("1.2.3")] [InlineData("99999999999999999")] [InlineData("٩٩٩٩٩٩٩٩٩٩٩٩٩٩٩٩٩")]
    public void ScaledNumber_still_rejects_garbage(string text) => ScaledNumber.TryParse(text, 3, out _).ShouldBeFalse();

    [Theory]
    [InlineData("٢٧/١١/٢٠٢٦")]
    [InlineData("27-11-2026")]
    [InlineData("27.11.2026")]
    [InlineData("٢٧-١١-٢٠٢٦")]
    [InlineData("27/11/2026")]
    public void Dates_accept_arabic_digits_and_common_separators(string text)
    {
        InputText.TryParseDate(text, out var d).ShouldBeTrue();
        d.ShouldBe(new DateOnly(2026, 11, 27));
    }

    [Fact] public void Bad_dates_are_refused() { InputText.TryParseDate("٣١/٢/٢٠٢٦", out _).ShouldBeFalse(); InputText.TryParseDate("", out _).ShouldBeFalse(); }

    [Fact]
    public void Line_entry_and_price_accept_arabic_text()
    {
        LineEntry.ParsePricePiastres("٦٨٫٥٠").ShouldBe(6850);
        LineEntry.ParsePricePiastres("68,5").ShouldBe(6850);
        var r = LineEntry.Parse("٢٫٥ علبة", ["علبة"]);
        r!.QuantityThousandths.ShouldBe(2500);
        LineEntry.Parse("٣*٦٨٫٥", ["علبة"])!.PricePiastres.ShouldBe(6850);
        LineEntry.Parse("٢,٥", [])!.QuantityThousandths.ShouldBe(2500);
    }
}

public class ReportExportScreenTests
{
    private sealed class Picker(string? path) : IReportSavePicker { public string? Name; public string? PickSavePath(string n, bool x) { Name = n; return path; } }

    [Fact]
    public void Suggested_name_uses_title_and_date_without_slashes()
    {
        ReportsViewModel.SuggestedFileName("ملخص الخزينة 27/11/2026", new DateTime(2026, 11, 28, 14, 30, 0), true).ShouldBe("ملخص الخزينة 27-11-2026 2026-11-28 2-30 م.xlsx");
        ReportsViewModel.SuggestedFileName("قيمة المخزون", new DateTime(2026, 11, 28, 9, 5, 0), false).ShouldBe("قيمة المخزون 2026-11-28 9-05 ص.csv");
    }

    [Fact]
    public async Task Export_writes_real_files_reports_the_path_and_refuses_a_locked_file()
    {
        var file = Path.Combine(Path.GetTempPath(), $"alabed-{Guid.NewGuid():N}.db");
        var dir = Path.Combine(Path.GetTempPath(), $"rwx-{Guid.NewGuid():N}"); Directory.CreateDirectory(dir);
        try
        {
            using var host = AppHost.Build(file);
            await AppHost.InitializeDatabaseAsync(host.Services);
            var gw = host.Services.GetRequiredService<IReportsGateway>();
            var xlsxPath = Path.Combine(dir, "a.xlsx"); var csvPath = Path.Combine(dir, "a.csv");
            var picker = new Picker(xlsxPath);
            var vm = new ReportsViewModel(gw, () => new DateTime(2026, 11, 28), picker);
            await vm.LoadAsync();
            vm.ExportExcelCommand.CanExecute(null).ShouldBeFalse();     // nothing shown yet
            vm.SelectedKind = ReportsViewModel.Kinds.First(k => k.Kind == ReportKind.StockValuation);
            await vm.RunAsync();
            vm.ExportExcelCommand.CanExecute(null).ShouldBeTrue();

            await vm.ExportExcelAsync();
            vm.IsError.ShouldBeFalse(); vm.Message.ShouldContain(xlsxPath);
            File.ReadAllBytes(xlsxPath).Take(2).ShouldBe(new byte[] { (byte)'P', (byte)'K' });
            picker.Name.ShouldBe("قيمة المخزون 2026-11-28 12-00 ص.xlsx");

            var csvVm = new ReportsViewModel(gw, () => new DateTime(2026, 11, 28), new Picker(csvPath));
            await csvVm.LoadAsync(); csvVm.SelectedKind = ReportsViewModel.Kinds.First(k => k.Kind == ReportKind.DailyTreasury); await csvVm.RunAsync();
            await csvVm.ExportCsvAsync();
            File.ReadAllBytes(csvPath).Take(3).ShouldBe(new byte[] { 0xEF, 0xBB, 0xBF });

            using (var locked = new FileStream(csvPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                await csvVm.ExportCsvAsync();
                csvVm.IsError.ShouldBeTrue(); csvVm.Message.ShouldContain("مفتوح");
            }

            var cancelVm = new ReportsViewModel(gw, () => new DateTime(2026, 11, 28), new Picker(null));
            await cancelVm.LoadAsync(); cancelVm.SelectedKind = ReportsViewModel.Kinds.First(k => k.Kind == ReportKind.LowStock); await cancelVm.RunAsync(); await cancelVm.ExportCsvAsync();
            cancelVm.IsError.ShouldBeFalse(); cancelVm.Message.ShouldContain("اتلغى");
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); if (File.Exists(file)) File.Delete(file); Directory.Delete(dir, true); }
    }
}

public class EscapeKeyTests
{
    [Fact]
    public async Task Esc_closes_a_confirm_one_press_at_a_time_and_reports_nothing_open_otherwise()
    {
        var file = Path.Combine(Path.GetTempPath(), $"alabed-{Guid.NewGuid():N}.db");
        try
        {
            using var host = AppHost.Build(file);
            await AppHost.InitializeDatabaseAsync(host.Services);
            var vm = host.Services.GetRequiredService<Alabed.Presentation.Core.Parties.PartiesViewModel>();
            vm.HandleAction("cancel").ShouldBeFalse();
            vm.HandleAction("save-post").ShouldBeFalse();
            var imp = host.Services.GetRequiredService<Alabed.Presentation.Core.Import.ItemImportViewModel>();
            imp.HandleAction("cancel").ShouldBeFalse();
            var sales = host.Services.GetRequiredService<SalesInvoiceViewModel>();
            sales.HandleAction("cancel").ShouldBeFalse();
            sales.OpenQuickAdd();
            sales.HasDialog.ShouldBeTrue();
            sales.HandleAction("cancel").ShouldBeTrue();
            sales.HasDialog.ShouldBeFalse();
            sales.HandleAction("cancel").ShouldBeFalse();
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); if (File.Exists(file)) File.Delete(file); }
    }
}
