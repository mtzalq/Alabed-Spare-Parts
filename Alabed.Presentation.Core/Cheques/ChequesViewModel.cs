using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Alabed.Domain.Common;
using Alabed.Grid;
using Alabed.Presentation.Core.Expenses;
using Alabed.Presentation.Core.Returns;
using Alabed.Presentation.Core.Sales;

namespace Alabed.Presentation.Core.Cheques;

public sealed record PartyOption(Guid Id, string Name);

public sealed record ChequeRow(Guid Id, ChequeDirection Direction, string Party, string Number, string Bank, DateOnly DueDate, Money Amount,
    ChequeStatus Status, string? Notes, string? BounceReason, int DaysToDue)
{
    public string DirectionText => Direction == ChequeDirection.Incoming ? "وارد" : "صادر";
    public string DueText => DueDate.ToString(Alabed.Presentation.Core.Common.AppFormat.DatePattern, CultureInfo.InvariantCulture);
    public string AmountText => Fmt.Money(Amount);
    public string StatusText => Status switch
    {
        ChequeStatus.Pending => DaysToDue < 0 ? $"تحت التحصيل (متأخر {-DaysToDue} يوم)" : DaysToDue == 0 ? "تحت التحصيل (يستحق النهاردة)" : $"تحت التحصيل (بعد {DaysToDue} يوم)",
        ChequeStatus.Collected => "محصل",
        _ => "مرتد: " + BounceReason,
    };
    public bool IsPending => Status == ChequeStatus.Pending;
}

public interface IChequesGateway
{
    Task<IReadOnlyList<PartyOption>> PartiesAsync(ChequeDirection direction, CancellationToken ct = default);
    Task<IReadOnlyList<PaymentMethodOption>> PaymentMethodsAsync(CancellationToken ct = default);
    Task RecordAsync(ChequeDirection direction, Guid partyId, string number, string bank, DateOnly due, decimal amountPounds, string? notes, CancellationToken ct = default);
    Task CollectAsync(Guid chequeId, Guid paymentMethodId, CancellationToken ct = default);
    Task BounceAsync(Guid chequeId, string reason, CancellationToken ct = default);
    /// <summary>Cheques newest due date first. DueWithinDays null = no due filter; otherwise pending cheques due within that many days (overdue included).</summary>
    Task<IReadOnlyList<ChequeRow>> ListAsync(ChequeStatus? status, int? dueWithinDays, CancellationToken ct = default);
}

/// <summary>Cheques (BNK-02/03/04, PO-05): record incoming (from a customer) or outgoing (to a supplier), collect into a treasury method, bounce with a reason, and see what is due soon.</summary>
public sealed partial class ChequesViewModel(IChequesGateway gateway, Func<DateTime>? clock = null) : ObservableObject
{
    public const int DueSoonDays = 7;
    private readonly Func<DateTime> now = clock ?? (() => DateTime.Now);

    public ObservableCollection<PartyOption> Parties { get; } = new();
    public ObservableCollection<PaymentMethodOption> PaymentMethods { get; } = new();
    public ObservableCollection<ChequeRow> Rows { get; } = new();
    public static IReadOnlyList<StatusFilter> StatusFilters { get; } =
        [new(null, "كل الحالات"), new(ChequeStatus.Pending, "تحت التحصيل"), new(ChequeStatus.Collected, "محصل"), new(ChequeStatus.Bounced, "مرتد")];

    [ObservableProperty] private bool isIncoming = true;
    [ObservableProperty] private PartyOption? selectedParty;
    [ObservableProperty] private string numberText = "";
    [ObservableProperty] private string bank = "";
    [ObservableProperty] private string dueDateText = "";
    [ObservableProperty] private string amountText = "";
    [ObservableProperty] private string notes = "";
    [ObservableProperty] private StatusFilter selectedFilter = StatusFilters[0];
    [ObservableProperty] private bool dueSoonOnly;
    [ObservableProperty] private ChequeRow? selectedRow;
    [ObservableProperty] private PaymentMethodOption? collectMethod;
    [ObservableProperty] private string bounceReason = "";
    [ObservableProperty] private string pendingTotalText = "0.00";
    [ObservableProperty] private string dueSoonText = "";
    [ObservableProperty] private string message = "";
    [ObservableProperty] private bool isError;

    public ChequeDirection Direction => IsIncoming ? ChequeDirection.Incoming : ChequeDirection.Outgoing;
    public string PartyLabel => IsIncoming ? "العميل:" : "المورد:";

    private void Report(bool error, string text) { IsError = error; Message = text; }

    partial void OnIsIncomingChanged(bool value) { OnPropertyChanged(nameof(PartyLabel)); _ = ReloadPartiesAsync(); }
    partial void OnSelectedFilterChanged(StatusFilter value) => _ = RefreshAsync();
    partial void OnDueSoonOnlyChanged(bool value) => _ = RefreshAsync();

    [RelayCommand]
    public async Task LoadAsync()
    {
        if (string.IsNullOrEmpty(DueDateText)) DueDateText = DateOnly.FromDateTime(now()).ToString(Alabed.Presentation.Core.Common.AppFormat.DatePattern, CultureInfo.InvariantCulture);
        PaymentMethods.Clear(); foreach (var m in await gateway.PaymentMethodsAsync()) PaymentMethods.Add(m);
        if (CollectMethod is null) { var cash = PaymentMethods.Where(m => m.IsCash).ToList(); CollectMethod = cash.Count == 1 ? cash[0] : null; }   // only the single cash method; never first-in-list
        await ReloadPartiesAsync();
        await RefreshAsync();
    }

    private async Task ReloadPartiesAsync()
    {
        Parties.Clear(); foreach (var p in await gateway.PartiesAsync(Direction)) Parties.Add(p);
        SelectedParty = Parties.FirstOrDefault();
    }

    public async Task RefreshAsync()
    {
        var rows = await gateway.ListAsync(SelectedFilter.Status, DueSoonOnly ? DueSoonDays : null);
        Rows.Clear(); foreach (var r in rows) Rows.Add(r);
        var pending = await gateway.ListAsync(ChequeStatus.Pending, null);
        PendingTotalText = Fmt.Money(Money.FromPiastres(pending.Where(r => r.Direction == ChequeDirection.Incoming).Sum(r => r.Amount.Piastres)));
        var soon = pending.Count(r => r.DaysToDue <= DueSoonDays);
        DueSoonText = soon == 0 ? "" : $"{soon} شيك مستحق خلال {DueSoonDays} أيام أو متأخر";
    }

    [RelayCommand]
    public async Task RecordAsync()
    {
        var problems = new List<string>();
        if (SelectedParty is null) problems.Add(IsIncoming ? "اختار العميل." : "اختار المورد.");
        if (string.IsNullOrWhiteSpace(NumberText)) problems.Add("اكتب رقم الشيك.");
        if (string.IsNullOrWhiteSpace(Bank)) problems.Add("اكتب اسم البنك.");
        if (!ExpensesViewModel.TryParseDate(DueDateText, out var due)) problems.Add("تاريخ الاستحقاق لازم يكون يوم/شهر/سنة، مثلا 27/11/2026.");
        if (!ScaledNumber.TryParse(AmountText?.Trim(), 2, out var piastres) || piastres <= 0) problems.Add("اكتب مبلغ أكبر من صفر.");
        if (problems.Count > 0) { Report(true, string.Join(" ", problems)); return; }
        try
        {
            await gateway.RecordAsync(Direction, SelectedParty!.Id, NumberText.Trim(), Bank.Trim(), due, piastres / 100m, string.IsNullOrWhiteSpace(Notes) ? null : Notes.Trim());
            Report(false, IsIncoming
                ? $"اتسجل شيك وارد {Fmt.Money(Money.FromPiastres(piastres))} ج تحت التحصيل. مديونية العميل مش هتنزل غير لما تحصّله."
                : $"اتسجل شيك صادر {Fmt.Money(Money.FromPiastres(piastres))} ج تحت التحصيل.");
            NumberText = ""; AmountText = ""; Notes = "";
            await RefreshAsync();
        }
        catch (DomainException ex) { Report(true, ReturnsText.Arabic(ex.Message)); }
    }

    [RelayCommand]
    public async Task CollectAsync()
    {
        if (SelectedRow is not { } row) { Report(true, "اختار الشيك من القائمة الأول."); return; }
        if (!row.IsPending) { Report(true, "الشيك ده مش تحت التحصيل."); return; }
        if (CollectMethod is null) { Report(true, "اختار الخزينة أو البنك اللي هيتحصّل فيه."); return; }
        try
        {
            await gateway.CollectAsync(row.Id, CollectMethod.Id);
            Report(false, $"اتحصّل الشيك رقم {row.Number} بقيمة {row.AmountText} ج في {CollectMethod.Name}.");
            await RefreshAsync();
        }
        catch (DomainException ex) { Report(true, ReturnsText.Arabic(ex.Message)); }
    }

    [RelayCommand]
    public async Task BounceAsync()
    {
        if (SelectedRow is not { } row) { Report(true, "اختار الشيك من القائمة الأول."); return; }
        if (row.Status == ChequeStatus.Bounced) { Report(true, "الشيك ده مرتد قبل كده."); return; }
        if (string.IsNullOrWhiteSpace(BounceReason)) { Report(true, "اكتب سبب الارتداد."); return; }
        try
        {
            await gateway.BounceAsync(row.Id, BounceReason.Trim());
            Report(false, row.Status == ChequeStatus.Collected
                ? $"اتسجل ارتداد الشيك رقم {row.Number} واتلغى سند التحصيل. المديونية رجعت زي ما كانت."
                : $"اتسجل ارتداد الشيك رقم {row.Number}.");
            BounceReason = ""; await RefreshAsync();
        }
        catch (DomainException ex) { Report(true, ReturnsText.Arabic(ex.Message)); }
    }
}

public sealed record StatusFilter(ChequeStatus? Status, string Label);
