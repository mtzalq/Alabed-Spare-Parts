using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Alabed.Presentation.Core.Cheques;
using Alabed.Presentation.Core.Expenses;
using Alabed.Presentation.Core.Returns;

namespace Alabed.Presentation.Core.Reports;

public enum ReportKind { PartyStatement, DailyTreasury, SalesProfit, StockValuation, LowStock, TopItems, DebtAgingCustomers, DebtAgingSuppliers, PurchasesByItem, PurchasesBySupplier, DueInstallments, IncomeStatement, BalanceSheet, ExpiringBatches }

public sealed record ReportKindOption(ReportKind Kind, string Label, bool NeedsParty, bool NeedsRange, bool NeedsSingleDate);

/// <summary>A report already formatted for display: headers, text cells, and summary lines (money right-aligned by the view via numeric columns).</summary>
public sealed record ReportTable(string Title, IReadOnlyList<string> Headers, IReadOnlyList<string[]> Rows, IReadOnlyList<string> Summary, IReadOnlyList<Alabed.Presentation.Core.Common.ReportHistorySection>? Histories = null, IReadOnlyList<string>? Warnings = null);

public interface IReportsGateway
{
    Task<IReadOnlyList<PartyOption>> AllPartiesAsync(CancellationToken ct = default);
    Task<ReportTable> RunAsync(ReportKind kind, Guid? partyId, DateOnly from, DateOnly to, CancellationToken ct = default);
    /// <summary>RPT-EXP: the report as .xlsx (xlsx=true) or .csv bytes.</summary>
    Task<byte[]> ExportAsync(ReportKind kind, Guid? partyId, DateOnly from, DateOnly to, bool xlsx, CancellationToken ct = default) => throw new NotSupportedException();
}

/// <summary>Save dialog for the exports. Returns the chosen full path, or null when the user cancels.</summary>
public interface IReportSavePicker { string? PickSavePath(string suggestedFileName, bool xlsx); }

/// <summary>Reports screen (RPT): pick a report and a period, see it as a table. Dates typed dd/MM/yyyy.</summary>
public sealed partial class ReportsViewModel(IReportsGateway gateway, Func<DateTime>? clock = null, IReportSavePicker? savePicker = null) : ObservableObject
{
    private (ReportKind Kind, Guid? Party, DateOnly From, DateOnly To)? lastRun;
    private readonly Func<DateTime> now = clock ?? (() => DateTime.Now);

    public static IReadOnlyList<ReportKindOption> Kinds { get; } =
    [
        new(ReportKind.PartyStatement, "كشف حساب عميل أو مورد", true, true, false),
        new(ReportKind.DailyTreasury, "ملخص الخزينة اليومي", false, false, true),
        new(ReportKind.SalesProfit, "ربح الأصناف المباعة (قبل المرتجعات والمصروفات)", false, true, false),
        new(ReportKind.StockValuation, "قيمة المخزون", false, false, false),
        new(ReportKind.LowStock, "أصناف تحت الحد الأدنى", false, false, false),
        new(ReportKind.TopItems, "الأصناف الأكثر مبيعا", false, true, false),
        new(ReportKind.DebtAgingCustomers, "أعمار ديون العملاء (كما في يوم)", false, false, true),
        new(ReportKind.PurchasesByItem, "المشتريات حسب الصنف", false, true, false),
        new(ReportKind.PurchasesBySupplier, "المشتريات حسب المورد", false, true, false),
        new(ReportKind.DebtAgingSuppliers, "أعمار ديون الموردين (كما في يوم)", false, false, true),
        new(ReportKind.DueInstallments, "الأقساط المستحقة (كما في يوم)", false, false, true),
        new(ReportKind.IncomeStatement, "قائمة الدخل (أرباح وخسائر)", false, true, false),
        new(ReportKind.BalanceSheet, "الميزانية المبسطة (كما في يوم)", false, false, true),
        // 11.1 (T16): the expiry report is fed by the batch pickers on the sale and transfer screens.
        new(ReportKind.ExpiringBatches, "الصلاحية (تشغيلات قرب انتهاء الصلاحية أو منتهية)", false, false, true),
    ];

    public ObservableCollection<PartyOption> Parties { get; } = new();
    [ObservableProperty] private ReportKindOption selectedKind = Kinds[0];
    [ObservableProperty] private PartyOption? selectedParty;
    [ObservableProperty] private string fromText = "";
    [ObservableProperty] private string toText = "";
    [ObservableProperty] private ReportTable? table;
    [ObservableProperty] private string message = "";
    [ObservableProperty] private bool isError;

    public bool NeedsParty => SelectedKind.NeedsParty;
    public bool NeedsRange => SelectedKind.NeedsRange;
    public bool NeedsSingleDate => SelectedKind.NeedsSingleDate;
    public string FromLabel => SelectedKind.NeedsSingleDate ? (SelectedKind.Kind is ReportKind.DailyTreasury ? "اليوم:" : "كما في يوم:") : "من:";

    partial void OnSelectedKindChanged(ReportKindOption value)
    { OnPropertyChanged(nameof(NeedsParty)); OnPropertyChanged(nameof(NeedsRange)); OnPropertyChanged(nameof(NeedsSingleDate)); OnPropertyChanged(nameof(FromLabel)); Table = null; Message = ""; }

    private void Report(bool error, string text) { IsError = error; Message = text; }

    [RelayCommand]
    public async Task LoadAsync()
    {
        var today = DateOnly.FromDateTime(now());
        if (string.IsNullOrEmpty(FromText)) FromText = new DateOnly(today.Year, today.Month, 1).ToString(Alabed.Presentation.Core.Common.AppFormat.DatePattern, CultureInfo.InvariantCulture);
        if (string.IsNullOrEmpty(ToText)) ToText = today.ToString(Alabed.Presentation.Core.Common.AppFormat.DatePattern, CultureInfo.InvariantCulture);
        Parties.Clear(); foreach (var p in await gateway.AllPartiesAsync()) Parties.Add(p);
        SelectedParty ??= Parties.FirstOrDefault();
    }

    [RelayCommand]
    public async Task RunAsync()
    {
        var problems = new List<string>();
        DateOnly from = default, to = default;
        if (SelectedKind.NeedsParty && SelectedParty is null) problems.Add("اختار العميل أو المورد.");
        if (SelectedKind.NeedsRange || SelectedKind.NeedsSingleDate)
        {
            if (!ExpensesViewModel.TryParseDate(FromText, out from)) problems.Add("التاريخ لازم يكون يوم/شهر/سنة، مثلا 27/11/2026.");
            if (SelectedKind.NeedsRange)
            {
                if (!ExpensesViewModel.TryParseDate(ToText, out to)) problems.Add("تاريخ النهاية لازم يكون يوم/شهر/سنة.");
                else if (to < from && problems.Count == 0) problems.Add("تاريخ النهاية لازم يكون بعد تاريخ البداية.");
            }
            else to = from;
        }
        if (problems.Count > 0) { Report(true, string.Join(" ", problems)); return; }
        try
        {
            Table = await gateway.RunAsync(SelectedKind.Kind, SelectedParty?.Id, from, to);
            lastRun = (SelectedKind.Kind, SelectedParty?.Id, from, to);
            Report(false, Table.Rows.Count == 0 ? "مفيش بيانات للتقرير ده في الفترة دي." : "");
        }
        catch (Exception ex) when (ex is Alabed.Domain.Common.DomainException or ArgumentException)
        { Report(true, ReturnsText.Arabic(ex.Message)); }
    }

    // ---- RPT-EXP: "تصدير Excel" / "تصدير CSV" export what is on screen (same report, period and party as the last run) ----
    public bool CanExport => Table is not null && lastRun is not null;
    partial void OnTableChanged(ReportTable? value) { OnPropertyChanged(nameof(CanExport)); ExportExcelCommand.NotifyCanExecuteChanged(); ExportCsvCommand.NotifyCanExecuteChanged(); }

    [RelayCommand(CanExecute = nameof(CanExport))] public Task ExportExcelAsync() => ExportAsync(true);
    [RelayCommand(CanExecute = nameof(CanExport))] public Task ExportCsvAsync() => ExportAsync(false);

    /// <summary>"{title} {yyyy-MM-dd h-mm ص/م}.xlsx": the owner's file name rule, 12-hour clock, Latin digits.</summary>
    public static string SuggestedFileName(string title, DateTime stamp, bool xlsx) => Alabed.Presentation.Core.Common.ExportLocations.FileName(title, stamp, xlsx ? "xlsx" : "csv");

    private async Task ExportAsync(bool xlsx)
    {
        if (Table is null || lastRun is not { } run) { Report(true, "اعرض التقرير الأول وبعدين صدّره."); return; }
        if (savePicker is null) { Report(true, "التصدير مش متاح هنا."); return; }
        var path = savePicker.PickSavePath(SuggestedFileName(Table.Title, now(), xlsx), xlsx);
        if (string.IsNullOrWhiteSpace(path)) { Report(false, "التصدير اتلغى. ما اتحفظش ملف."); return; }
        try
        {
            var bytes = await gateway.ExportAsync(run.Kind, run.Party, run.From, run.To, xlsx);
            await File.WriteAllBytesAsync(path, bytes);
            Report(false, $"اتحفظ الملف هنا: {path}");
        }
        catch (IOException)
        { Report(true, "الملف مفتوح في برنامج تاني (Excel غالبا). اقفله وجرب تاني، أو اختار اسم مختلف."); }
        catch (UnauthorizedAccessException)
        { Report(true, "مش قادر أحفظ في المكان ده. اختار فولدر تاني، زي سطح المكتب أو المستندات."); }
        catch (Exception ex) when (ex is Alabed.Domain.Common.DomainException or ArgumentException)
        { Report(true, ReturnsText.Arabic(ex.Message)); }
    }
}
