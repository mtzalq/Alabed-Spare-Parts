using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Alabed.Application;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.Common;
using Alabed.Presentation.Core.Returns;
using Alabed.Presentation.Core.Sales;
using Alabed.Printing;

namespace Alabed.Presentation.Core.History;

public enum InvoiceHistoryKind { Sales, Purchases }

/// <summary>One option in the status filter of the history screen. null = every status.</summary>
public sealed record StatusFilterOption(DocumentStatus? Status, string Label);

/// <summary>
/// One row on the invoice history screen. Money/date sort keys ride along because the grid
/// sorts bound text lexically; the SortMemberPath properties keep the real order.
/// </summary>
public sealed record InvoiceHistoryListRow(Guid Id, string? Number, DateOnly Date, TimeOnly? Time, string PartyName, Money Total, Money Paid, DocumentStatus Status)
{
    public string NumberText => string.IsNullOrWhiteSpace(Number) ? "(مسودة)" : Number!;
    public string DateText => AppFormat.Date(Date);
    public string TimeText => Time is { } t ? AppFormat.Time(t) : "—";
    public string TotalText => Fmt.Money(Total);
    public string PaidText => Fmt.Money(Paid);
    public Money Remaining => Money.FromPiastres(Total.Piastres - Paid.Piastres);
    public string RemainingText => Fmt.Money(Remaining);
    public string StatusText => Status switch { DocumentStatus.Draft => "مسودة", DocumentStatus.Posted => "مرحّلة", _ => "ملغية" };
    public DateTime DateSort => Date.ToDateTime(default);
    public TimeOnly TimeSort => Time ?? default;
    public decimal TotalSort => Total.ToPounds();
    public decimal PaidSort => Paid.ToPounds();
    public decimal RemainingSort => Remaining.ToPounds();
}

/// <summary>Reads the invoice history (any status, filtered) from the backend.</summary>
public interface IInvoiceHistoryGateway
{
    Task<IReadOnlyList<InvoiceHistoryRow>> ListAsync(InvoiceHistoryKind kind, DocumentStatus? status, DateOnly? from, DateOnly? to, string? numberContains, CancellationToken ct = default);
    /// <summary>Rebuilds the print model of one posted invoice from its stored snapshots (GEN-04). Null when the document is not previewable.</summary>
    Task<InvoicePrintModel?> BuildPostedPrintModelAsync(InvoiceHistoryKind kind, Guid invoiceId, CancellationToken ct = default) => Task.FromResult<InvoicePrintModel?>(null);
    /// <summary>The backend's own check (CanEdit) for editing a posted invoice. Null = editing is not offered for this kind.</summary>
    Task<Alabed.Application.Services.EditEligibility?> CanEditAsync(InvoiceHistoryKind kind, Guid invoiceId, CancellationToken ct = default) => Task.FromResult<Alabed.Application.Services.EditEligibility?>(null);
}

/// <summary>
/// Invoice history list (D-UX-4/11): search by number, status and date filters, a real table
/// with sorting and column choice, Excel/PDF export and print preview. One screen serves sales
/// and purchases; the kind decides the title and the party column header.
/// </summary>
public sealed partial class InvoiceHistoryViewModel : ObservableObject
{
    private readonly IInvoiceHistoryGateway gateway;
    private readonly IFileSavePicker? savePicker;
    private readonly ITablePrinter? printer;
    private readonly Func<DateTime> now;

    public InvoiceHistoryViewModel(InvoiceHistoryKind kind, IInvoiceHistoryGateway gateway, IFileSavePicker? savePicker = null, ITablePrinter? printer = null, Func<DateTime>? clock = null)
    { Kind = kind; this.gateway = gateway; this.savePicker = savePicker; this.printer = printer; now = clock ?? (() => DateTime.Now); }

    public InvoiceHistoryKind Kind { get; }
    public string Title => Kind == InvoiceHistoryKind.Sales ? "سجل فواتير البيع" : "سجل فواتير الشراء";
    public string PartyHeader => Kind == InvoiceHistoryKind.Sales ? "العميل" : "المورد";
    public string EmptyText => Kind == InvoiceHistoryKind.Sales
        ? "مفيش فواتير بيع مطابقة. غيّر البحث أو الحالة أو التواريخ ودوّر تاني."
        : "مفيش فواتير شراء مطابقة. غيّر البحث أو الحالة أو التواريخ ودوّر تاني.";

    public static IReadOnlyList<StatusFilterOption> StatusOptions { get; } =
        [new(null, "كل الحالات"), new(DocumentStatus.Posted, "المرحّلة"), new(DocumentStatus.Draft, "المسودات"), new(DocumentStatus.Voided, "الملغية")];

    public ObservableCollection<InvoiceHistoryListRow> Rows { get; } = new();
    [ObservableProperty] private InvoiceHistoryListRow? selectedRow;
    [ObservableProperty] private string searchText = "";
    /// <summary>Set by the host: opens the posted invoice (sales or purchase, by this screen's kind) in its screen in edit mode.</summary>
    public Func<Guid, Task>? OpenEdit { get; set; }
    /// <summary>The edit button is offered for sales and purchases; the real CanEdit check runs when it is pressed, and again at save.</summary>
    public bool CanOfferEdit => OpenEdit is not null;

    [RelayCommand]
    public async Task EditInvoiceAsync(InvoiceHistoryListRow? row)
    {
        row ??= SelectedRow;
        if (row is null) { Report(true, "اختار فاتورة من الجدول الأول."); return; }
        if (OpenEdit is null) { Report(true, "تعديل الفاتورة مش متاح هنا."); return; }
        if (row.Status == DocumentStatus.Draft) { Report(false, "المسودة تتعدل من شاشة الفاتورة نفسها، من زر المسودات."); return; }
        if (row.Status == DocumentStatus.Voided) { Report(true, "الفاتورة دي ملغية ومينفعش تتعدل."); return; }
        try
        {
            var e = await gateway.CanEditAsync(Kind, row.Id);
            if (e is null) { Report(true, "تعديل الفاتورة مش متاح هنا."); return; }
            if (!e.Allowed) { Report(true, e.Message ?? "مينفعش تعدّل الفاتورة دي."); return; }
        }
        catch (DomainException ex) { Report(true, ReturnsText.Arabic(ex.Message)); return; }
        await OpenEdit(row.Id);
    }

    /// <summary>Invoice print preview; null in tests and headless runs.</summary>
    public IInvoicePrinter? Printer { get; set; }
    [ObservableProperty] private StatusFilterOption selectedStatus = StatusOptions[0];
    [ObservableProperty] private string fromText = "";
    [ObservableProperty] private string toText = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasNoRows))] private bool hasRows;
    public bool HasNoRows => !HasRows;
    [ObservableProperty] private string countText = "";
    [ObservableProperty] private string message = "";
    [ObservableProperty] private bool isError;

    private void Report(bool error, string text) { IsError = error; Message = text; }

    partial void OnSelectedStatusChanged(StatusFilterOption value) => _ = RefreshAsync();

    [RelayCommand]
    public async Task LoadAsync()
    {
        var today = DateOnly.FromDateTime(now());
        if (FromText.Length == 0) FromText = AppFormat.Date(new DateOnly(today.Year, today.Month, 1));
        if (ToText.Length == 0) ToText = AppFormat.Date(today);
        await RefreshAsync();
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (!AppFormat.TryParseDate(FromText, out var from)) { Report(true, "تاريخ البداية لازم يكون بالشكل يوم/شهر/سنة."); return; }
        if (!AppFormat.TryParseDate(ToText, out var to)) { Report(true, "تاريخ النهاية لازم يكون بالشكل يوم/شهر/سنة."); return; }
        if (to < from) { Report(true, "تاريخ النهاية لازم يكون بعد تاريخ البداية."); return; }
        try
        {
            var rows = await gateway.ListAsync(Kind, SelectedStatus.Status, from, to, string.IsNullOrWhiteSpace(SearchText) ? null : SearchText.Trim());
            Rows.Clear();
            foreach (var r in rows) Rows.Add(Map(r));
            HasRows = Rows.Count > 0;
            CountText = $"عدد الفواتير: {Rows.Count}";
            Report(false, HasRows ? "" : EmptyText);
        }
        catch (Exception ex) when (ex is DomainException or ArgumentException) { Report(true, ReturnsText.Arabic(ex.Message)); }
    }

    private InvoiceHistoryListRow Map(InvoiceHistoryRow r) => new(
        r.InvoiceId, r.Number, r.Date, r.Time,
        r.PartyName ?? (Kind == InvoiceHistoryKind.Sales ? "عميل نقدي" : "—"),
        r.Total, r.PaidAmount, r.Status);

    /// <summary>"{title} {yyyy-MM-dd h-mm ص/م}.{ext}": the owner's file name rule.</summary>
    public string SuggestedFileName(string extension) => ExportLocations.FileName(Title, now(), extension);

    /// <summary>The grid as a typed table for the Excel export (numbers as numbers, the date as a date).</summary>
    public ReportTable BuildExportTable() => new(Title,
        [new ExportColumn("الرقم"), new ExportColumn("التاريخ", ExportColumnKind.Date), new ExportColumn("الساعة"), new ExportColumn(PartyHeader),
         new ExportColumn("الإجمالي", ExportColumnKind.Money), new ExportColumn("المدفوع", ExportColumnKind.Money), new ExportColumn("المتبقي", ExportColumnKind.Money), new ExportColumn("الحالة")],
        Rows.Select(r => (IReadOnlyList<object?>)new object?[]
            { r.Number ?? "", r.Date, r.TimeText, r.PartyName, r.Total, r.Paid, r.Remaining, r.StatusText }).ToList());

    /// <summary>The grid as a print model: title, day+date+time stamp, footer totals.</summary>
    public TablePrintModel BuildPrintModel()
    {
        var cols = new[]
        {
            new TablePrintColumn("الرقم", false, 1.1f), new TablePrintColumn("التاريخ", false, 1.1f), new TablePrintColumn("الساعة", false, 0.9f),
            new TablePrintColumn(PartyHeader, false, 2.6f),
            new TablePrintColumn("الإجمالي (ج)", true, 1.2f), new TablePrintColumn("المدفوع (ج)", true, 1.2f), new TablePrintColumn("المتبقي (ج)", true, 1.2f),
            new TablePrintColumn("الحالة", false, 0.9f),
        };
        var rows = Rows.Select(r => (IReadOnlyList<string>)new[]
            { r.NumberText, r.DateText, r.TimeText, r.PartyName, r.TotalText, r.PaidText, r.RemainingText, r.StatusText }).ToList();
        var total = Money.FromPiastres(Rows.Sum(r => r.Total.Piastres));
        var remaining = Money.FromPiastres(Rows.Sum(r => r.Remaining.Piastres));
        return new TablePrintModel(Title, AppFormat.Stamp(now()), cols, rows,
            $"عدد الفواتير: {Rows.Count} · مجموع الإجمالي: {Fmt.Money(total)} ج · مجموع المتبقي: {Fmt.Money(remaining)} ج");
    }

    [RelayCommand]
    public async Task ExportExcelAsync()
    {
        if (Rows.Count == 0) { Report(true, "مفيش فواتير للتصدير. دوّر الأول."); return; }
        if (savePicker is null) { Report(true, "التصدير مش متاح هنا."); return; }
        var path = savePicker.PickSavePath(SuggestedFileName("xlsx"), "ملف Excel", "xlsx");
        if (string.IsNullOrWhiteSpace(path)) { Report(false, "التصدير اتلغى. ما اتحفظش ملف."); return; }
        try
        {
            await File.WriteAllBytesAsync(path, ReportExportService.ExportXlsx(BuildExportTable()));
            Report(false, $"اتحفظ الملف هنا: {path}");
        }
        catch (IOException) { Report(true, "الملف مفتوح في برنامج تاني (Excel غالبا). اقفله وجرب تاني، أو اختار اسم مختلف."); }
        catch (UnauthorizedAccessException) { Report(true, "مش قادر أحفظ في المكان ده. اختار فولدر تاني، زي سطح المكتب أو المستندات."); }
    }

    [RelayCommand]
    public void ExportPdf()
    {
        if (Rows.Count == 0) { Report(true, "مفيش فواتير للتصدير. دوّر الأول."); return; }
        if (printer is null) { Report(true, "التصدير مش متاح هنا."); return; }
        var path = printer.SaveTablePdf(BuildPrintModel(), SuggestedFileName("pdf"));
        Report(false, path is null ? "التصدير اتلغى. ما اتحفظش ملف." : $"اتحفظ الملف هنا: {path}");
    }

    [RelayCommand]
    public void Preview()
    {
        if (Rows.Count == 0) { Report(true, "مفيش فواتير للمعاينة. دوّر الأول."); return; }
        if (printer is null) { Report(true, "المعاينة مش متاحة هنا."); return; }
        printer.PreviewTable(BuildPrintModel(), SuggestedFileName("pdf"));
    }

    /// <summary>
    /// Opens the selected invoice itself in the print preview (read-only, GEN-04: the stored snapshot).
    /// Drafts open from the invoice screen's drafts list instead; a voided invoice keeps its number and
    /// previews with a ملغية note. The purchase builder refuses voided documents, so they report unavailable.
    /// </summary>
    [RelayCommand]
    public async Task OpenInvoiceAsync(InvoiceHistoryListRow? row)
    {
        row ??= SelectedRow;
        if (row is null) { Report(true, "اختار فاتورة من الجدول الأول."); return; }
        if (row.Status == DocumentStatus.Draft) { Report(false, "المسودة تتفتح من شاشة الفاتورة نفسها، من زر المسودات."); return; }
        if (Printer is null) { Report(true, "المعاينة مش متاحة هنا."); return; }
        var model = await gateway.BuildPostedPrintModelAsync(Kind, row.Id);
        if (model is null)
        {
            Report(true, row.Status == DocumentStatus.Voided
                ? "الفاتورة دي مش متاحة دلوقتي."
                : "الفاتورة دي مش متاحة دلوقتي.");
            return;
        }
        if (row.Status == DocumentStatus.Voided && model.FooterNote?.Contains("ملغية") != true)
            model = model with { FooterNote = string.IsNullOrWhiteSpace(model.FooterNote) ? "فاتورة ملغية" : $"{model.FooterNote} · فاتورة ملغية" };
        Printer.Preview(model);
        Report(false, "");
    }
}
