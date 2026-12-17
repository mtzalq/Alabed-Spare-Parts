using Alabed.Application;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.Common;
using Alabed.Presentation.Core.History;
using Shouldly;
using Xunit;

/// <summary>Invoice history screen (D-UX-4/11): filters reach the gateway, rows format right, exports follow the owner rules.</summary>
public class HistoryScreenTests
{
    sealed class FakeGateway : IInvoiceHistoryGateway
    {
        public InvoiceHistoryKind GotKind; public DocumentStatus? GotStatus; public DateOnly? GotFrom; public DateOnly? GotTo; public string? GotNumber;
        public List<InvoiceHistoryRow> Rows = [];
        public Task<IReadOnlyList<InvoiceHistoryRow>> ListAsync(InvoiceHistoryKind kind, DocumentStatus? status, DateOnly? from, DateOnly? to, string? numberContains, CancellationToken ct = default)
        { GotKind = kind; GotStatus = status; GotFrom = from; GotTo = to; GotNumber = numberContains; return Task.FromResult((IReadOnlyList<InvoiceHistoryRow>)Rows); }
    }

    sealed class FakeSavePicker : IFileSavePicker
    {
        public string? GotName; public string? GotExt; public string PathToReturn = Path.Combine(Path.GetTempPath(), $"rw-hist-{Guid.NewGuid():N}.xlsx");
        public string? PickSavePath(string suggestedFileName, string filterLabel, string extension) { GotName = suggestedFileName; GotExt = extension; return PathToReturn; }
    }

    sealed class FakePrinter : ITablePrinter
    {
        public Alabed.Printing.TablePrintModel? Got; public string? GotName;
        public void PreviewTable(Alabed.Printing.TablePrintModel model, string suggestedFileName) { Got = model; GotName = suggestedFileName; }
        public string? SaveTablePdf(Alabed.Printing.TablePrintModel model, string suggestedFileName) { Got = model; GotName = suggestedFileName; return null; }
    }

    static readonly DateTime FixedNow = new(2026, 11, 30, 14, 30, 0);
    static InvoiceHistoryRow Row(string? number, decimal total, decimal paid, DocumentStatus st, TimeOnly? time = null) =>
        new(Guid.NewGuid(), number, new DateOnly(2026, 11, 29), null, "شركة الفتح", Money.FromPounds(total), Money.FromPounds(paid), st, time);

    static (InvoiceHistoryViewModel vm, FakeGateway gw) Make(InvoiceHistoryKind kind = InvoiceHistoryKind.Sales)
    {
        var gw = new FakeGateway();
        return (new InvoiceHistoryViewModel(kind, gw, clock: () => FixedNow), gw);
    }

    [Fact]
    public async Task Load_defaults_to_the_current_month_and_passes_filters_to_the_gateway()
    {
        var (vm, gw) = Make();
        await vm.LoadAsync();
        gw.GotFrom.ShouldBe(new DateOnly(2026, 11, 1));
        gw.GotTo.ShouldBe(new DateOnly(2026, 11, 30));
        gw.GotStatus.ShouldBeNull();
        vm.SelectedStatus = InvoiceHistoryViewModel.StatusOptions[1];   // المرحّلة → refreshes
        await vm.RefreshAsync();
        gw.GotStatus.ShouldBe(DocumentStatus.Posted);
        vm.SearchText = " 1042 ";
        await vm.RefreshAsync();
        gw.GotNumber.ShouldBe("1042");
        gw.GotKind.ShouldBe(InvoiceHistoryKind.Sales);
    }

    [Fact]
    public async Task Rows_format_date_time_money_and_status_by_the_owner_rules()
    {
        var gw2 = new FakeGateway { Rows = { Row("1042", 100m, 40m, DocumentStatus.Posted, new TimeOnly(14, 30)), Row(null, 50m, 50m, DocumentStatus.Draft) } };
        var vm2 = new InvoiceHistoryViewModel(InvoiceHistoryKind.Sales, gw2, clock: () => FixedNow);
        await vm2.LoadAsync();
        vm2.Rows.Count.ShouldBe(2);
        var first = vm2.Rows[0];
        first.DateText.ShouldBe("29/11/2026");
        first.TimeText.ShouldBe("2:30 م");
        first.RemainingText.ShouldBe("60.00");
        first.StatusText.ShouldBe("مرحّلة");
        vm2.Rows[1].NumberText.ShouldBe("(مسودة)");
        vm2.Rows[1].StatusText.ShouldBe("مسودة");
        vm2.HasNoRows.ShouldBeFalse();
        vm2.CountText.ShouldBe("عدد الفواتير: 2");
    }

    [Fact]
    public async Task Null_time_shows_a_dash_and_a_missing_party_gets_a_plain_label()
    {
        var gw = new FakeGateway { Rows = { new InvoiceHistoryRow(Guid.NewGuid(), "7", new DateOnly(2026, 11, 29), null, null, Money.FromPounds(10m), Money.FromPounds(10m), DocumentStatus.Posted, null) } };
        var vm = new InvoiceHistoryViewModel(InvoiceHistoryKind.Sales, gw, clock: () => FixedNow);
        await vm.LoadAsync();
        vm.Rows[0].TimeText.ShouldBe("—");
        vm.Rows[0].PartyName.ShouldBe("عميل نقدي");
    }

    [Fact]
    public async Task Empty_result_shows_the_empty_state_help()
    {
        var (vm, _) = Make(InvoiceHistoryKind.Purchases);
        await vm.LoadAsync();
        vm.HasNoRows.ShouldBeTrue();
        vm.Message.ShouldBe(vm.EmptyText);
        vm.IsError.ShouldBeFalse();
        vm.PartyHeader.ShouldBe("المورد");
        vm.Title.ShouldBe("سجل فواتير الشراء");
    }

    [Fact]
    public async Task Bad_dates_are_refused_with_a_plain_message()
    {
        var (vm, _) = Make();
        vm.FromText = "30/11/2026"; vm.ToText = "01/11/2026";
        await vm.RefreshAsync();
        vm.IsError.ShouldBeTrue();
        vm.Message.ShouldContain("بعد تاريخ البداية");
    }

    [Fact]
    public void Suggested_file_name_follows_the_owner_rule()
    {
        var (vm, _) = Make();
        vm.SuggestedFileName("xlsx").ShouldBe("سجل فواتير البيع 2026-11-30 2-30 م.xlsx");
        vm.SuggestedFileName("pdf").ShouldBe("سجل فواتير البيع 2026-11-30 2-30 م.pdf");
    }

    [Fact]
    public async Task Excel_export_writes_a_real_xlsx_with_typed_cells()
    {
        var gw = new FakeGateway { Rows = { Row("1042", 100m, 40m, DocumentStatus.Posted, new TimeOnly(14, 30)) } };
        var picker = new FakeSavePicker();
        var vm = new InvoiceHistoryViewModel(InvoiceHistoryKind.Sales, gw, picker, clock: () => FixedNow);
        await vm.LoadAsync();
        await vm.ExportExcelAsync();
        picker.GotName.ShouldBe("سجل فواتير البيع 2026-11-30 2-30 م.xlsx");
        picker.GotExt.ShouldBe("xlsx");
        var bytes = await File.ReadAllBytesAsync(picker.PathToReturn);
        bytes.Length.ShouldBeGreaterThan(1000);
        bytes[0].ShouldBe((byte)'P'); bytes[1].ShouldBe((byte)'K');   // xlsx is a zip
        vm.Message.ShouldContain("اتحفظ الملف");
        File.Delete(picker.PathToReturn);
        var table = vm.BuildExportTable();
        table.Columns.Select(c => c.Kind).ShouldBe([ExportColumnKind.Text, ExportColumnKind.Date, ExportColumnKind.Text, ExportColumnKind.Text, ExportColumnKind.Money, ExportColumnKind.Money, ExportColumnKind.Money, ExportColumnKind.Text]);
    }

    [Fact]
    public async Task Print_model_carries_the_stamp_and_footer_totals()
    {
        var gw = new FakeGateway { Rows = { Row("1042", 100m, 40m, DocumentStatus.Posted, new TimeOnly(14, 30)), Row("1043", 50m, 0m, DocumentStatus.Posted) } };
        var printer = new FakePrinter();
        var vm = new InvoiceHistoryViewModel(InvoiceHistoryKind.Sales, gw, printer: printer, clock: () => FixedNow);
        await vm.LoadAsync();
        vm.Preview();
        printer.Got.ShouldNotBeNull();
        printer.Got!.StampText.ShouldBe("الاثنين 30/11/2026 2:30 م");
        printer.Got.Columns.Count.ShouldBe(8);
        printer.Got.Rows.Count.ShouldBe(2);
        printer.Got.FooterNote.ShouldContain("عدد الفواتير: 2");
        printer.Got.FooterNote.ShouldContain("مجموع المتبقي: 110.00");
        printer.GotName.ShouldBe("سجل فواتير البيع 2026-11-30 2-30 م.pdf");
    }

    [Fact]
    public async Task Export_without_rows_is_refused_before_touching_the_disk()
    {
        var picker = new FakeSavePicker();
        var printer = new FakePrinter();
        var (vm, _) = Make();
        await vm.LoadAsync();
        await vm.ExportExcelAsync();
        vm.IsError.ShouldBeTrue();
        picker.GotName.ShouldBeNull();
        vm.ExportPdf();
        printer.Got.ShouldBeNull();
        vm.Preview();
        printer.Got.ShouldBeNull();
    }
}
