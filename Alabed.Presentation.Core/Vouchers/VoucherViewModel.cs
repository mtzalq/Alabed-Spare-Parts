using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Alabed.Domain.Common;
using Alabed.Grid;
using Alabed.Presentation.Core.Common;
using Alabed.Presentation.Core.Returns;
using Alabed.Presentation.Core.Sales;
using Alabed.Printing;

namespace Alabed.Presentation.Core.Vouchers;

public sealed record VoucherParty(Guid Id, string Name);

public sealed record VoucherListRow(Guid Id, string Number, DateOnly Date, string PartyName, Money Amount, Money Unallocated, string Method,
    string? SourceDocumentNumber = null)
{
    /// <summary>Grid display only: a collection taken with an invoice has no voucher number, so a plain hyphen shows instead of a blank. Never invents a number.</summary>
    public string NumberText => string.IsNullOrWhiteSpace(Number) ? "-" : Number;
    public string DateText => AppFormat.Date(Date);
    public string AmountText => Fmt.Money(Amount);
    public string UnallocatedText => Fmt.Money(Unallocated);
    /// <summary>"من فاتورة 1042" when the voucher is allocated to an invoice; empty otherwise.</summary>
    public string SourceText => string.IsNullOrEmpty(SourceDocumentNumber) ? "" : $"من فاتورة {SourceDocumentNumber}";
}

/// <summary>Everything the printed voucher needs, ready from the service: no formatting decisions left to the sheet.</summary>
public sealed record VoucherPrintData(
    string Number, DateOnly Date, TimeOnly? Time, PaymentDirection Direction,
    string PartyName, Money Amount, string MethodName, string? Notes, string? SourceDocumentNumber,
    Money PartyBalanceBefore, Money PartyBalanceAfter, DocumentStatus Status, string? VoidReason, DateTime? VoidedAt,
    IReadOnlyList<VoucherAllocationRow> AllocatedTo, long UnallocatedPiastres);

public interface IVouchersGateway
{
    /// <summary>Active customers (receipt) or suppliers (payment) matching the text. Both-type parties appear in each.</summary>
    Task<IReadOnlyList<VoucherParty>> PartiesAsync(PaymentDirection direction, string? query, CancellationToken ct = default);
    Task<IReadOnlyList<PaymentMethodOption>> PaymentMethodsAsync(CancellationToken ct = default);
    /// <summary>Records the voucher on the party's account (no invoice picked). Returns the voucher number.</summary>
    Task<string> RecordAsync(DateOnly date, Guid partyId, PaymentDirection direction, decimal amountPounds, Guid paymentMethodId, string? notes, CancellationToken ct = default, TimeOnly? time = null);
    Task VoidAsync(Guid paymentId, string reason, CancellationToken ct = default);
    /// <summary>Stage 11.2 (D17): the print data of one voucher - header, party, balance before and after. Null when it is not there.</summary>
    Task<VoucherPrintData?> PrintDataAsync(Guid paymentId, CancellationToken ct = default);
    /// <summary>Posted vouchers of this direction, newest first.</summary>
    Task<IReadOnlyList<VoucherListRow>> ListAsync(PaymentDirection direction, DateOnly? from, string? numberContains, CancellationToken ct = default);
}

/// <summary>
/// Receipt voucher (F4, money in from a customer) and payment voucher (F5, money out to a supplier).
/// Records on the party's account; matching it to a particular invoice is not part of this screen.
/// </summary>
public sealed partial class VoucherViewModel(IVouchersGateway gateway, PaymentDirection direction, Func<DateTime>? clock = null) : ObservableObject, IShortcutTarget
{
    /// <summary>Stage 11.2 (D17): host printing of the selected voucher. Optional: no printer on non-Windows hosts.</summary>
    public IVoucherPrinter? Printer { get; set; }
    /// <summary>Shop name and phone on the voucher - the same source the sales screen uses.</summary>
    public Alabed.Presentation.Core.Settings.PrintSettingsState? Settings { get; set; }

    private readonly Func<DateTime> now = clock ?? (() => DateTime.Now);
    public PaymentDirection Direction { get; } = direction;
    public bool IsReceipt => Direction == PaymentDirection.Receipt;
    public string ScreenTitle => IsReceipt ? "سند قبض (فلوس داخلة من عميل)" : "سند صرف (فلوس خارجة لمورد)";
    public string PartyLabel => IsReceipt ? "العميل:" : "المورد:";
    public string RecordButton => IsReceipt ? "سجّل سند القبض" : "سجّل سند الصرف";
    private string Noun => IsReceipt ? "سند قبض" : "سند صرف";

    public ObservableCollection<VoucherParty> Parties { get; } = new();
    public ObservableCollection<PaymentMethodOption> PaymentMethods { get; } = new();
    public ObservableCollection<VoucherListRow> Rows { get; } = new();

    /// <summary>12-hour time of the voucher ("2:30 م"), default = now, picked from the time field.</summary>
    [ObservableProperty] private string timeText = "";
    [ObservableProperty] private VoucherParty? selectedParty;
    [ObservableProperty] private string partyQuery = "";
    [ObservableProperty] private PaymentMethodOption? selectedPaymentMethod;
    [ObservableProperty] private string dateText = "";
    [ObservableProperty] private string amountText = "";
    [ObservableProperty] private string notes = "";
    [ObservableProperty] private bool showAllMonths;
    [ObservableProperty] private VoucherListRow? selectedRow;
    [ObservableProperty] private string voidReason = "";
    [ObservableProperty] private string totalText = "0.00";
    [ObservableProperty] private string message = "";
    [ObservableProperty] private bool isError;

    private void Report(bool error, string text) { IsError = error; Message = text; }

    partial void OnShowAllMonthsChanged(bool value) => _ = RefreshAsync();
    partial void OnPartyQueryChanged(string value) => _ = LoadPartiesAsync();

    public bool HandleAction(string actionId)
    {
        if (actionId == "save-post") { _ = RecordAsync(); return true; }
        return false;
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        DateText = AppFormat.Date(DateOnly.FromDateTime(now())); TimeText = AppFormat.Time(TimeOnly.FromDateTime(now()));
        PaymentMethods.Clear(); foreach (var m in await gateway.PaymentMethodsAsync()) PaymentMethods.Add(m);
        if (SelectedPaymentMethod is null) { var cash = PaymentMethods.Where(m => m.IsCash).ToList(); SelectedPaymentMethod = cash.Count == 1 ? cash[0] : null; }   // only the single cash method; never first-in-list
        await LoadPartiesAsync();
        await RefreshAsync();
    }

    public async Task LoadPartiesAsync()
    {
        var keep = SelectedParty;
        var list = await gateway.PartiesAsync(Direction, PartyQuery?.Trim());
        Parties.Clear(); foreach (var p in list) Parties.Add(p);
        SelectedParty = Parties.FirstOrDefault(p => p.Id == keep?.Id) ?? (list.Count == 1 ? list[0] : keep);
    }

    public async Task RefreshAsync()
    {
        var today = DateOnly.FromDateTime(now());
        DateOnly? from = ShowAllMonths ? null : new DateOnly(today.Year, today.Month, 1);
        Rows.Clear();
        foreach (var r in await gateway.ListAsync(Direction, from, null)) Rows.Add(r);
        TotalText = Fmt.Money(Money.FromPiastres(Rows.Sum(r => r.Amount.Piastres)));
    }

    [RelayCommand]
    public async Task RecordAsync()
    {
        var problems = new List<string>();
        if (SelectedParty is null) problems.Add(IsReceipt ? "اختار العميل." : "اختار المورد.");
        if (!InputText.TryParseDate(DateText?.Trim(), out var date)) problems.Add("التاريخ لازم يكون بالشكل يوم/شهر/سنة، مثلا 27/11/2026.");
        if (!ScaledNumber.TryParse(AmountText?.Trim(), 2, out var piastres) || piastres <= 0) problems.Add("اكتب مبلغ أكبر من صفر.");
        if (SelectedPaymentMethod is null) problems.Add("اختار الخزينة أو طريقة الدفع.");
        if (problems.Count > 0) { Report(true, string.Join(" ", problems)); return; }
        try
        {
            var number = await gateway.RecordAsync(date, SelectedParty!.Id, Direction, piastres / 100m, SelectedPaymentMethod!.Id, string.IsNullOrWhiteSpace(Notes) ? null : Notes.Trim(), default, AppFormat.TryParseTime(TimeText, out var picked) ? picked : null);
            Report(false, $"اتسجل {Noun} رقم {number} بقيمة {Fmt.Money(Money.FromPiastres(piastres))} ج على حساب {SelectedParty.Name}.");
            AmountText = ""; Notes = "";
            await RefreshAsync();
        }
        catch (DomainException ex) { Report(true, ReturnsText.Arabic(ex.Message)); }
    }

    /// <summary>Stage 11.2 (D17): opens the printed voucher - amount in words, method, and the balance before and after.</summary>
    [RelayCommand]
    public async Task PrintAsync()
    {
        if (SelectedRow is not { } row) { Report(true, "اختار سند من القايمة الأول."); return; }
        if (Printer is null) { Report(true, "الطباعة مش متاحة هنا."); return; }
        var data = await gateway.PrintDataAsync(row.Id);
        if (data is null) { Report(true, "السند مش موجود."); return; }
        var amountText = Fmt.Money(data.Amount);
        Printer.Preview(new VoucherPrintModel(
            Settings?.Current.ShopName ?? "", Settings?.Current.Phone ?? "",
            data.Direction == PaymentDirection.Receipt ? "سند قبض" : "سند صرف",
            data.Number, AppFormat.Date(data.Date), data.Time is { } t ? AppFormat.Time(t) : "",
            data.Direction == PaymentDirection.Receipt ? "العميل" : "المورد", data.PartyName,
            amountText, VoucherPrint.WordsFor(amountText), data.MethodName,
            data.Notes,
            string.IsNullOrWhiteSpace(data.SourceDocumentNumber) ? null : "من فاتورة " + data.SourceDocumentNumber,
            "الرصيد قبل السند: " + Fmt.Money(data.PartyBalanceBefore) + " · الرصيد بعد السند: " + Fmt.Money(data.PartyBalanceAfter),
            AppFormat.Stamp(now()),
            data.Status == DocumentStatus.Voided, data.VoidReason,
            data.VoidedAt is { } v ? AppFormat.Stamp(v) : null,
            AllocatedTo: data.AllocatedTo, UnallocatedPiastres: data.UnallocatedPiastres));
    }

    [RelayCommand]
    public async Task VoidAsync()
    {
        if (SelectedRow is not { } row) { Report(true, "اختار السند اللي عايز تلغيه من القائمة."); return; }
        if (string.IsNullOrWhiteSpace(VoidReason)) { Report(true, "اكتب سبب الإلغاء. السند هيفضل ظاهر ومعاه السبب."); return; }
        try
        {
            await gateway.VoidAsync(row.Id, VoidReason.Trim());
            Report(false, $"اتلغى {Noun} رقم {row.Number}. السند الملغي مبيظهرش في القايمة دي.");
            VoidReason = ""; await RefreshAsync();
        }
        catch (DomainException ex) { Report(true, ReturnsText.Arabic(ex.Message)); }
    }
}
