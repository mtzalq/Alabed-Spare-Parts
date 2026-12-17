using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Alabed.Domain.Common;
using Alabed.Grid;
using Alabed.Presentation.Core.Returns;
using Alabed.Presentation.Core.Sales;

namespace Alabed.Presentation.Core.Parties;

/// <summary>A customer or supplier as the list and the pickers show them.</summary>
public sealed record PartyRow(Guid Id, string Code, string Name, PartyType Type, string? Phone, string? Address, bool IsActive)
{
    public string TypeText => Type switch { PartyType.Customer => "عميل", PartyType.Supplier => "مورد", _ => "عميل ومورد" };
    public string PhoneText => Phone ?? "";
    public string StatusText => IsActive ? "" : "موقوف";
}

public interface IPartiesGateway
{
    /// <summary>Active and stopped parties matching the text (name, phone or code); empty text lists all. The walk-in cash customer is never listed.</summary>
    Task<IReadOnlyList<PartyRow>> SearchAsync(string? query, PartyType? only, bool includeStopped, CancellationToken ct = default);
    /// <summary>Type-ahead suggestions for the invoice screens: active only, prefix matches first, small list (backend v35). suppliers=true lists Supplier+Both, false lists Customer+Both.</summary>
    Task<IReadOnlyList<PartyRow>> SuggestAsync(string? text, bool suppliers, CancellationToken ct = default) =>
        SearchAsync(text, suppliers ? PartyType.Supplier : PartyType.Customer, false, ct);
    Task<PartyRow> AddAsync(string name, PartyType type, string? phone, string? address, CancellationToken ct = default);
    Task UpdateAsync(Guid id, string name, PartyType type, string? phone, string? address, CancellationToken ct = default);
    Task SetActiveAsync(Guid id, bool active, CancellationToken ct = default);
    /// <summary>Opening balance (مدين = he owes us, دائن = we owe him), recorded once per party.</summary>
    Task AddOpeningBalanceAsync(Guid id, long piastres, BalanceSide side, DateOnly date, CancellationToken ct = default);
}

/// <summary>Customers and suppliers: list, search, add, edit, stop. Opening balance with a plain confirm.</summary>
public sealed partial class PartiesViewModel(IPartiesGateway gateway, Func<DateTime>? clock = null) : ObservableObject, IShortcutTarget
{
    /// <summary>Esc closes an open confirm. Nothing else is handled here.</summary>
    public bool HandleAction(string actionId)
    {
        if (actionId != "cancel") return false;
        if (IsConfirmingOpening) { IsConfirmingOpening = false; return true; }
        return false;
    }

    private readonly Func<DateTime> now = clock ?? (() => DateTime.Now);
    public ObservableCollection<PartyRow> Rows { get; } = new();

    [ObservableProperty] private string searchText = "";
    [ObservableProperty] private bool showStopped;
    [ObservableProperty] private PartyRow? selected;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Title), nameof(SaveLabel), nameof(CanOpening), nameof(StopLabel))] private bool isEditing;
    [ObservableProperty] private string name = "";
    [ObservableProperty] private string phone = "";
    [ObservableProperty] private string address = "";
    [ObservableProperty] private bool isCustomer = true;
    [ObservableProperty] private bool isSupplier;
    [ObservableProperty] private string openingText = "";
    [ObservableProperty] private bool openingTheyOweUs = true;
    [ObservableProperty] private bool isConfirmingOpening;
    [ObservableProperty] private string confirmOpeningText = "";
    [ObservableProperty] private bool askSameName;
    [ObservableProperty] private string message = "";
    [ObservableProperty] private bool isError;

    private PartyRow? editing;
    private readonly HashSet<Guid> openingDone = new();
    private bool sameNameConfirmed;
    public string Title => IsEditing ? $"تعديل: {editing?.Name}" : "عميل أو مورد جديد";
    public string SaveLabel => IsEditing ? "احفظ التعديل" : "احفظ";
    public bool CanOpening => IsEditing;
    public string StopLabel => editing is { IsActive: false } ? "رجّعه للشغل" : "وقّفه (مايظهرش في الاختيار)";

    private void Report(bool error, string text) { IsError = error; Message = text; }
    partial void OnNameChanged(string value) { sameNameConfirmed = false; AskSameName = false; }
    partial void OnShowStoppedChanged(bool value) => _ = RefreshAsync();
    partial void OnSearchTextChanged(string value) => _ = RefreshAsync();
    partial void OnSelectedChanged(PartyRow? value) { if (value is not null) Open(value); }

    private PartyType? CurrentType => (IsCustomer, IsSupplier) switch { (true, true) => PartyType.Both, (true, false) => PartyType.Customer, (false, true) => PartyType.Supplier, _ => null };

    [RelayCommand] public Task LoadAsync() => RefreshAsync();

    public async Task RefreshAsync()
    {
        var list = await gateway.SearchAsync(SearchText, null, ShowStopped);
        Rows.Clear(); foreach (var r in list) Rows.Add(r);
    }

    private void Open(PartyRow p)
    {
        editing = p; IsEditing = true;
        Name = p.Name; Phone = p.Phone ?? ""; Address = p.Address ?? "";
        IsCustomer = p.Type is PartyType.Customer or PartyType.Both; IsSupplier = p.Type is PartyType.Supplier or PartyType.Both;
        OpeningText = ""; IsConfirmingOpening = false; AskSameName = false; OnPropertyChanged(nameof(Title)); OnPropertyChanged(nameof(StopLabel));
        Report(false, "");
    }

    [RelayCommand]
    public void StartNew()
    {
        editing = null; IsEditing = false; Selected = null;
        Name = ""; Phone = ""; Address = ""; IsCustomer = true; IsSupplier = false; OpeningText = ""; IsConfirmingOpening = false; AskSameName = false;
        OnPropertyChanged(nameof(Title)); OnPropertyChanged(nameof(StopLabel));
        Report(false, "");
    }

    [RelayCommand]
    public async Task SaveAsync()
    {
        if (string.IsNullOrWhiteSpace(Name)) { Report(true, "اكتب الاسم الأول."); return; }
        if (CurrentType is not { } type) { Report(true, "اختار عميل أو مورد (أو الاتنين)."); return; }
        try
        {
            if (!sameNameConfirmed)
            {
                var same = await gateway.SearchAsync(Name.Trim(), null, true);
                if (same.Any(p => p.Name == Name.Trim() && p.Id != editing?.Id))
                { AskSameName = true; Report(true, "في حد بنفس الاسم ده متسجل. لو هو شخص تاني دوس \"احفظ برضه\"، ولو هو نفسه دوّر عليه من القائمة."); return; }
            }
            if (editing is null)
            {
                var row = await gateway.AddAsync(Name.Trim(), type, Opt(Phone), Opt(Address));
                await RefreshAsync(); Open(row); Selected = Rows.FirstOrDefault(r => r.Id == row.Id);
                Report(false, $"اتسجّل {row.TypeText} \"{row.Name}\". لو ليه رصيد قديم اكتبه تحت.");
            }
            else
            {
                await gateway.UpdateAsync(editing.Id, Name.Trim(), type, Opt(Phone), Opt(Address));
                var id = editing.Id; await RefreshAsync();
                var fresh = Rows.FirstOrDefault(r => r.Id == id);
                if (fresh is not null) { editing = fresh; OnPropertyChanged(nameof(Title)); }
                Report(false, "اتحفظ التعديل.");
            }
            AskSameName = false;
        }
        catch (DomainException ex) { Report(true, ReturnsText.Arabic(ex.Message)); }
    }

    [RelayCommand] public Task SaveAnywayAsync() { sameNameConfirmed = true; return SaveAsync(); }

    private static string? Opt(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    [RelayCommand]
    public async Task ToggleStopAsync()
    {
        if (editing is null) return;
        try
        {
            await gateway.SetActiveAsync(editing.Id, !editing.IsActive);
            var id = editing.Id; await RefreshAsync();
            editing = Rows.FirstOrDefault(r => r.Id == id) ?? editing with { IsActive = !editing.IsActive };
            OnPropertyChanged(nameof(StopLabel));
            Report(false, editing.IsActive ? "رجع للشغل." : "اتوقّف ومش هيظهر في اختيار العميل أو المورد. الحساب القديم محفوظ.");
        }
        catch (DomainException ex) { Report(true, ReturnsText.Arabic(ex.Message)); }
    }

    // ---- opening balance ----
    [RelayCommand]
    public void AskOpening()
    {
        if (editing is null) { Report(true, "احفظ الاسم الأول وبعدين سجّل الرصيد."); return; }
        if (openingDone.Contains(editing.Id)) { Report(true, "الرصيد القديم اتسجّل لـ " + editing.Name + " قبل كده. متكررهوش عشان ميتحسبش مرتين."); return; }
        if (!ScaledNumber.TryParse(OpeningText?.Trim(), 2, out var p) || p <= 0) { Report(true, "اكتب مبلغ الرصيد أكبر من صفر."); return; }
        ConfirmOpeningText = OpeningTheyOweUs
            ? $"هيتسجل إن {editing.Name} عليه {Fmt.Money(Money.FromPiastres(p))} ج لينا. الرصيد بيتضاف على حسابه ومينفعش تعدّله من هنا بعد كده. تكمّل؟"
            : $"هيتسجل إن {editing.Name} ليه {Fmt.Money(Money.FromPiastres(p))} ج عندنا. الرصيد بيتضاف على حسابه ومينفعش تعدّله من هنا بعد كده. تكمّل؟";
        IsConfirmingOpening = true;
    }

    [RelayCommand] public void CancelOpening() => IsConfirmingOpening = false;

    [RelayCommand]
    public async Task ConfirmOpeningAsync()
    {
        if (!IsConfirmingOpening || editing is null) return;
        IsConfirmingOpening = false;
        if (!ScaledNumber.TryParse(OpeningText?.Trim(), 2, out var p) || p <= 0) return;
        try
        {
            await gateway.AddOpeningBalanceAsync(editing.Id, p, OpeningTheyOweUs ? BalanceSide.Debit : BalanceSide.Credit, DateOnly.FromDateTime(now()));
            openingDone.Add(editing.Id); OpeningText = "";
            Report(false, "اتسجّل الرصيد القديم.");
        }
        catch (DomainException ex) { Report(true, ReturnsText.Arabic(ex.Message)); }
    }
}
