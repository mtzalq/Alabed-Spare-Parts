using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Alabed.Presentation.Core;

/// <summary>Screen not built yet. The shell shows an honest empty state, not fake data.</summary>
/// <summary>A screen that can handle global keys from the table (F9 etc.). Return true when handled.</summary>
public interface IShortcutTarget { bool HandleAction(string actionId); }

public sealed class PlaceholderViewModel(NavItem item)
{
    public string Title => item.TitleAr;
    public string Key => item.Key;
    public string Message => "الشاشة دي لسه متبنتش";
}

public sealed partial class TabViewModel(NavItem item) : ObservableObject
{
    public NavItem Item => item;
    public string TitleAr => item.TitleAr;
    public int? AltDigit => item.AltDigit;
    [ObservableProperty] private bool isActive;
}

/// <summary>Training mode runs on a separate database file (SYS-09). Switching restarts the app on the other file; the real database is never touched.</summary>
public enum TrainingAction { Enter, Exit, Fresh }

/// <summary>Which database this run uses. Set once at startup.</summary>
public sealed record AppMode(bool IsTraining);

public partial class ShellViewModel : ObservableObject
{
    /// <summary>Bottom status text: real version from the assembly and today's date (DEF-123), no hardcoded values.</summary>
    public string StatusLine => $"قاعدة البيانات: متصل · الإصدار {(typeof(ShellViewModel).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}" : "1.0")} · {Common.AppFormat.Date(DateTime.Now)}";

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowWarehouseNotice))] private bool hasWarehouseUpgradeNotice;
    public bool ShowWarehouseNotice => HasWarehouseUpgradeNotice || TrainingSeedBlocked;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowWarehouseNotice)), NotifyPropertyChangedFor(nameof(WarehouseUpgradeMessage))] private bool trainingSeedBlocked;
    public string WarehouseUpgradeMessage => TrainingSeedBlocked ? "بيانات التدريب ماتجهزتش لأن مفيش مخزن رئيسي محدد. افتح إدارة المخازن وعيّن الرئيسي، وبعدها افتح وضع التدريب من جديد." : "مفيش مخزن رئيسي متحدد. اختار مخزن لكل مستند جديد، أو افتح إدارة المخازن وعيّن الرئيسي.";
    [RelayCommand] private void ManageWarehouses() { HasWarehouseUpgradeNotice = false; TrainingSeedBlocked = false; OpenScreen(NavCatalog.StockTransfer); }
    [RelayCommand] private void DismissWarehouseNotice() { HasWarehouseUpgradeNotice = false; TrainingSeedBlocked = false; }

    [ObservableProperty] private bool isTrainingMode;
    /// <summary>From Settings; shown in the header. Empty until the owner enters it.</summary>
    [ObservableProperty] private string shopName = "";
    public event Action<TrainingAction>? TrainingRequested;

    private readonly Func<NavItem, object> screenFactory;
    private readonly Dictionary<string, object> screens = new();

    public ShellViewModel(Func<NavItem, object>? screenFactory = null)
    {
        this.screenFactory = screenFactory ?? (i => new PlaceholderViewModel(i));
        Tabs = NavCatalog.Tabs.Select(t => new TabViewModel(t)).ToList();
        NavigateTo(NavCatalog.Home);
    }

    public Action? LogoutRequested { get; set; }
    /// <summary>A sales invoice with lines that was not posted yet. Closing, logging out or switching to training would lose it.</summary>
    public bool HasUnfinishedInvoice => screens.Values.OfType<Sales.SalesInvoiceViewModel>().Any(v => v.Lines.Count > 0 && v.PostedNumber is null);

    /// <summary>Normal exit: every invoice screen flushes its pending autosave. A failure is returned, never swallowed, so the host can warn before closing.</summary>
    public async Task<IReadOnlyList<string>> FlushAutosavesAsync()
    {
        var failures = new List<string>();
        foreach (var vm in screens.Values.OfType<Sales.SalesInvoiceViewModel>())
            try { await vm.FlushAutosaveAsync(); } catch (Exception ex) { failures.Add(ex.Message); }
        foreach (var vm in screens.Values.OfType<Purchases.PurchaseInvoiceViewModel>())
            try { await vm.FlushAutosaveAsync(); } catch (Exception ex) { failures.Add(ex.Message); }
        return failures;
    }
    /// <summary>Raised for global actions that are not navigation (F2..F12 etc); the current screen or host handles them.</summary>
    public event Action<string>? ActionRaised;

    public IReadOnlyList<TabViewModel> Tabs { get; }
    public IReadOnlyList<NavItem> MoreItems => NavCatalog.MoreItems;
    public NavItem MoreTab => NavCatalog.MoreTab;

    [ObservableProperty] private NavItem current = NavCatalog.Home;
    [ObservableProperty] private object? currentScreen;
    [ObservableProperty] private bool isMoreOpen;

    [RelayCommand]
    private void Navigate(object? target)
    {
        var item = target as NavItem ?? (target as TabViewModel)?.Item;
        if (item is not null) NavigateTo(item);
    }

    /// <summary>After a restore the database is closed until the app restarts: no other screen may open.</summary>
    public bool IsNavLocked { get; set; }

    /// <summary>Open a screen by its nav item from outside the shell (first-run offer).</summary>
    public void OpenScreen(NavItem item) => NavigateTo(item);

    private void NavigateTo(NavItem item)
    {
        if (IsNavLocked) return;
        IsMoreOpen = false;
        if (item.Key == "training") { TrainingRequested?.Invoke(IsTrainingMode ? TrainingAction.Exit : TrainingAction.Enter); return; }
        if (item.Key == "training-wipe") { TrainingRequested?.Invoke(TrainingAction.Fresh); return; }
        if (item.Key == "logout") { LogoutRequested?.Invoke(); return; }
        if (item.Key == "more") { IsMoreOpen = true; return; }
        if (Current.Key != item.Key) previous = Current;
        Current = item;
        foreach (var t in Tabs) t.IsActive = t.Item == item;
        // Screens are cached per tab: leaving the sales tab must not throw away an unfinished invoice (PO-42/49).
        if (!screens.TryGetValue(item.Key, out var screen)) screens[item.Key] = screen = screenFactory(item);
        CurrentScreen = screen;
        var warehouse = screen switch {
            Sales.SalesInvoiceViewModel sale => sale.Warehouse,
            Returns.SalesReturnViewModel ret => ret.Warehouse,
            Purchases.PurchaseInvoiceViewModel purchase => purchase.Warehouse,
            StockCount.StockCountViewModel count => count.Warehouse,
            _ => null
        };
        if (warehouse is not null) { warehouse.OpenManagement = () => OpenScreen(NavCatalog.StockTransfer); if (screen is not Purchases.PurchaseInvoiceViewModel && screen is not StockCount.StockCountViewModel) _ = LoadSafelyAsync(warehouse.LoadAsync); }

        // List screens refresh from the database every time they are opened.
        LoadError = "";
        if (screen is Hub.HubViewModel hub) { hub.Navigate = NavigateTo; _ = LoadSafelyAsync(hub.RefreshAsync); }
        if (screen is Transfers.TreasuryTransferViewModel tt) _ = LoadSafelyAsync(tt.LoadAsync);
        if (screen is Transfers.StockTransferViewModel st2) _ = LoadSafelyAsync(st2.LoadAsync);
        if (screen is Dashboard.DashboardViewModel dash) { dash.Navigate = NavigateTo; _ = LoadSafelyAsync(dash.LoadAsync); }
        if (screen is Settings.SettingsViewModel st) _ = LoadSafelyAsync(st.LoadAsync);
        if (screen is Settings.PaymentMethodsViewModel pms) _ = LoadSafelyAsync(pms.LoadAsync);
        if (screen is StockCount.StockCountViewModel sc) _ = LoadSafelyAsync(sc.LoadAsync);
        if (screen is Parties.PartiesViewModel pt) _ = LoadSafelyAsync(pt.LoadAsync);
        if (screen is Purchases.PurchaseInvoiceViewModel pur) _ = LoadSafelyAsync(pur.LoadAsync);
        if (screen is Income.IncomeViewModel inc) _ = LoadSafelyAsync(inc.LoadAsync);
        if (screen is Vouchers.VoucherViewModel vc) _ = LoadSafelyAsync(vc.LoadAsync);
        if (screen is Expenses.ExpensesViewModel ex) _ = LoadSafelyAsync(ex.LoadAsync);
        if (screen is Cheques.ChequesViewModel ch) _ = LoadSafelyAsync(ch.LoadAsync);
        if (screen is Reports.ReportsViewModel rp) _ = LoadSafelyAsync(rp.LoadAsync);
        if (screen is History.InvoiceHistoryViewModel hi) _ = LoadSafelyAsync(hi.LoadAsync);
        if (screen is Restore.RestoreViewModel rs) _ = LoadSafelyAsync(rs.LoadAsync);
    }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasLoadError))] private string loadError = "";
    public bool HasLoadError => LoadError.Length > 0;

    /// <summary>List screens load without blocking the tab switch. A failure must show a plain message, never an empty screen with no word (and never a raw exception).</summary>
    public async Task LoadSafelyAsync(Func<Task> load)
    {
        try { await load(); }
        catch (Exception) { LoadError = "مقدرتش أفتح بيانات الشاشة دي. افتحها تاني، ولو فضلت كده اقفل البرنامج وافتحه."; }
    }

    private NavItem? previous;

    /// <summary>Esc on the help screen goes back to where the user came from.</summary>
    /// <summary>Esc on a screen: lets it close its topmost popup or confirm. False when nothing was open.</summary>
    public bool CancelCurrent() => CurrentScreen is IShortcutTarget t && t.HandleAction("cancel");

    public bool GoBackFromHelp()
    {
        if (CurrentScreen is not Help.HelpViewModel) return false;
        NavigateTo(previous is null || previous.Key == "help" ? NavCatalog.Home : previous);
        return true;
    }

    /// <summary>"مرتجع من الفاتورة": opens the sales return screen with the posted invoice already loaded.</summary>
    public async Task OpenSalesReturnAsync(string invoiceNumber)
    {
        NavigateTo(NavCatalog.SalesReturn);
        if (CurrentScreen is Returns.SalesReturnViewModel vm) await vm.OpenForInvoiceAsync(invoiceNumber);
    }

    /// <summary>"عدّل الفاتورة" from the history: opens the posted sales invoice in the sales screen, in edit mode.</summary>
    public async Task OpenSalesEditAsync(Guid invoiceId)
    {
        NavigateTo(NavCatalog.Sales);
        if (CurrentScreen is Sales.SalesInvoiceViewModel vm) await vm.OpenPostedAsync(invoiceId, true);
    }

    /// <summary>"عدّل الفاتورة" from the purchase history: opens the posted purchase invoice in the purchase screen, in edit mode.</summary>
    public async Task OpenPurchaseEditAsync(Guid invoiceId)
    {
        NavigateTo(NavCatalog.Purchases);
        if (CurrentScreen is Purchases.PurchaseInvoiceViewModel vm) await vm.OpenPostedAsync(invoiceId, true);
    }

    [RelayCommand] private void ToggleMore() => IsMoreOpen = !IsMoreOpen;

    /// <summary>Run a key-table action id. Navigation is handled here; anything else is raised.</summary>
    public bool Execute(string actionId)
    {
        if (actionId == "nav:more") { ToggleMore(); return true; }
        if (actionId.StartsWith("nav:"))
        {
            var item = NavCatalog.Tabs.FirstOrDefault(i => i.Key == actionId[4..]);
            if (item is null) return false;
            NavigateTo(item); return true;
        }
        if (KeyBindingTable.All.All(b => b.ActionId != actionId)) return false;
        if (actionId == "new-purchase" && CurrentScreen is not Purchases.PurchaseInvoiceViewModel) { NavigateTo(NavCatalog.Purchases); return true; }
        if (actionId == "receipt-voucher" && CurrentScreen is not Vouchers.VoucherViewModel { IsReceipt: true }) { NavigateTo(NavCatalog.ReceiptVoucher); return true; }
        if (actionId == "payment-voucher" && CurrentScreen is not Vouchers.VoucherViewModel { IsReceipt: false }) { NavigateTo(NavCatalog.PaymentVoucher); return true; }
        if (CurrentScreen is IShortcutTarget target && target.HandleAction(actionId)) return true;
        if (actionId == "help") { NavigateTo(NavCatalog.Help); return true; }
        ActionRaised?.Invoke(actionId);
        return true;
    }
}
