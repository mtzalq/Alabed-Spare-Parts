using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.Sales;

namespace Alabed.Presentation.Core.Dashboard;

public sealed record DebtorRow(string Name, Money Outstanding, int OldestDaysPast)
{
    public string OutstandingText => Fmt.Money(Outstanding);
    public string DaysText => OldestDaysPast <= 0 ? "مش متأخر" : OldestDaysPast.ToString(CultureInfo.InvariantCulture) + " يوم";
}

/// <summary>
/// One row of the manager list at the top of the home screen (owner direction 2, Dec 10): what needs the owner
/// today, why, how much, and the screen that answers it. Severity is "danger", "warn" or "info" for the view.
/// </summary>
public sealed record DashboardAction(string Title, string Detail, string AmountText, string Severity, NavItem? Target)
{
    public bool HasDetail => Detail.Length > 0;
    public bool HasAmount => AmountText.Length > 0;
}

public sealed record DashboardData(Money TodaySales, Money TodayReceipts, Money CashInDrawer,
    Money IncomingDue, Money IncomingOverdue, Money OutgoingDue, Money OutgoingOverdue, int LowStockCount, IReadOnlyList<DebtorRow> TopDebtors, IReadOnlyList<Alabed.Presentation.Core.Common.AccountingEventLine>? SalesHistory = null, int ApproximateBusinessDateRows = 0);

public interface IDashboardGateway
{
    Task<DashboardData> GetAsync(int topDebtors, CancellationToken ct = default);
}

/// <summary>DSH-01/04: the home tiles, every number read from the backend (no sample values). Refreshes each time Home opens.</summary>
public sealed partial class DashboardViewModel : ObservableObject
{
    private readonly IDashboardGateway gateway;

    public DashboardViewModel(IDashboardGateway gateway, IProfitCardGateway? profitGateway = null, Func<DateTime>? clock = null)
    {
        this.gateway = gateway;
        Profit = new ProfitCardViewModel(profitGateway ?? new UnwiredProfitCard(), clock);
    }

    /// <summary>The net profit card at the top of the home screen (own period, own service).</summary>
    public ProfitCardViewModel Profit { get; }

    /// <summary>Set by the shell: opens the screen a manager row points at.</summary>
    public Action<NavItem>? Navigate { get; set; }

    public ObservableCollection<Alabed.Presentation.Core.Common.AccountingEventLine> SalesHistory { get; } = new();
    public ObservableCollection<DebtorRow> Debtors { get; } = new();
    public ObservableCollection<string> Alerts { get; } = new();
    /// <summary>What needs the owner today, most urgent first. Empty is the normal quiet day, never a fake row.</summary>
    public ObservableCollection<DashboardAction> Actions { get; } = new();

    [ObservableProperty] private string todaySales = "0.00";
    [ObservableProperty] private string todayReceipts = "0.00";
    [ObservableProperty] private string cashInDrawer = "0.00";
    [ObservableProperty] private string incomingCheques = "0.00";
    [ObservableProperty] private string incomingNote = "";
    [ObservableProperty] private string outgoingCheques = "0.00";
    [ObservableProperty] private string outgoingNote = "";
    [ObservableProperty] private string lowStock = "0";
    [ObservableProperty] private bool hasDebtors;
    [ObservableProperty] private bool hasAlerts;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasNoActions))] private bool hasActions;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasNoActions))] private bool isLoadingActions;
    /// <summary>True when the list could not be read: the card must say so, never "nothing needs you".</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasNoActions))] private bool hasActionsError;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasNoSalesHistory))] private bool hasSalesHistory;
    [ObservableProperty] private string actionsCountText = "";
    /// <summary>«التفاصيل» on the strip opens the four figures behind the net profit. Off by default: no hero card.</summary>
    [ObservableProperty] private bool showFullCard;

    public bool HasNoActions => !HasActions && !IsLoadingActions && !HasActionsError;
    public bool HasNoSalesHistory => !HasSalesHistory;

    [RelayCommand] private void Open(DashboardAction? row) { if (row?.Target is not null) Navigate?.Invoke(row.Target); }

    [RelayCommand]
    public async Task LoadAsync()
    {
        IsLoadingActions = true; HasActionsError = false;
        try { await LoadCoreAsync(); }
        catch (Exception)
        {
            // A failed read must not read as a quiet day: the card says it could not check, and the shell shows its own line.
            HasActionsError = true; HasActions = false; Actions.Clear(); ActionsCountText = "";
            throw;
        }
        finally { IsLoadingActions = false; }
    }

    private async Task LoadCoreAsync()
    {
        await Profit.LoadAsync();
        var d = await gateway.GetAsync(10);
        TodaySales = Fmt.Money(d.TodaySales); TodayReceipts = Fmt.Money(d.TodayReceipts); CashInDrawer = Fmt.Money(d.CashInDrawer);
        IncomingCheques = Fmt.Money(d.IncomingDue + d.IncomingOverdue);
        IncomingNote = d.IncomingOverdue.Piastres > 0 ? $"منها متأخر {Fmt.Money(d.IncomingOverdue)} ج" : "ليك الأسبوع ده وما قبله";
        OutgoingCheques = Fmt.Money(d.OutgoingDue + d.OutgoingOverdue);
        OutgoingNote = d.OutgoingOverdue.Piastres > 0 ? $"منها متأخر {Fmt.Money(d.OutgoingOverdue)} ج" : "عليك الأسبوع ده وما قبله";
        LowStock = d.LowStockCount.ToString(CultureInfo.InvariantCulture);
        Debtors.Clear(); foreach (var r in d.TopDebtors) Debtors.Add(r);
        HasDebtors = Debtors.Count > 0;
        SalesHistory.Clear(); foreach(var row in d.SalesHistory ?? []) SalesHistory.Add(row);
        HasSalesHistory = SalesHistory.Count > 0;
        Alerts.Clear();
        if(d.ApproximateBusinessDateRows > 0) Alerts.Add($"تنبيه: {d.ApproximateBusinessDateRows} حركة قديمة بتاريخ تقريبي. راجع المستند الأصلي.");
        if (d.LowStockCount > 0) Alerts.Add($"{d.LowStockCount} صنف تحت الحد الأدنى. شوفهم من التقارير.");
        if (d.IncomingOverdue.Piastres > 0) Alerts.Add($"شيكات ليك متأخرة بقيمة {Fmt.Money(d.IncomingOverdue)} ج.");
        if (d.OutgoingOverdue.Piastres > 0) Alerts.Add($"شيكات عليك متأخرة بقيمة {Fmt.Money(d.OutgoingOverdue)} ج.");
        if (d.TopDebtors.FirstOrDefault(x => x.OldestDaysPast > 60) is { } old) Alerts.Add($"مديونية {old.Name} ({Fmt.Money(old.Outstanding)} ج) متأخرة أكتر من 60 يوم.");
        HasAlerts = Alerts.Count > 0;
        BuildActions(d);
    }

    /// <summary>Only the real work, most urgent first. Nothing is invented: a quiet day leaves the list empty.</summary>
    private void BuildActions(DashboardData d)
    {
        var rows = new List<DashboardAction>();

        if (d.OutgoingOverdue.Piastres > 0)
            rows.Add(new DashboardAction("شيكات عليك متأخرة", "ميعادها فات ولازم تتغطى",
                ProfitCardViewModel.MoneyText(d.OutgoingOverdue) + " ج", "danger", NavCatalog.Cheques));

        if (d.IncomingOverdue.Piastres > 0)
            rows.Add(new DashboardAction("شيكات ليك متأخرة", "ميعادها فات ولسه متحصلتش",
                ProfitCardViewModel.MoneyText(d.IncomingOverdue) + " ج", "warn", NavCatalog.Cheques));

        foreach (var debtor in d.TopDebtors.Where(x => x.OldestDaysPast > 0).Take(4))
            rows.Add(new DashboardAction($"مديونية {debtor.Name}", $"أقدم فاتورة عليها {debtor.OldestDaysPast} يوم",
                ProfitCardViewModel.MoneyText(debtor.Outstanding) + " ج", "warn", NavCatalog.Parties));

        if (d.LowStockCount > 0)
            rows.Add(new DashboardAction("أصناف تحت الحد الأدنى", $"{d.LowStockCount} صنف محتاجين شراء", "", "info", NavCatalog.Inventory));

        if (d.ApproximateBusinessDateRows > 0)
            rows.Add(new DashboardAction("حركات بتاريخ تقريبي", $"{d.ApproximateBusinessDateRows} حركة محتاجة مراجعة", "", "info", NavCatalog.Reports));

        Actions.Clear();
        foreach (var row in rows) Actions.Add(row);
        HasActions = Actions.Count > 0;
        ActionsCountText = Actions.Count switch
        {
            0 => "",
            1 => "حاجة واحدة",
            2 => "حاجتين",
            >= 3 and <= 10 => $"{Actions.Count} حاجات",
            _ => $"{Actions.Count} حاجة",
        };
    }

    /// <summary>Only used when the app is built without the profit service: the card shows its error state, never fake zeros.</summary>
    private sealed class UnwiredProfitCard : IProfitCardGateway
    {
        public Task<ProfitCardData> GetAsync(DateOnly from, DateOnly to, CancellationToken ct = default) =>
            throw new NotSupportedException("profit card service is not wired");
    }
}
