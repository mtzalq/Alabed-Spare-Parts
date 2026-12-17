using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Alabed.Printing;

namespace Alabed.Presentation.Core.Settings;

/// <summary>Shop header and print choices (PRN-01/03, SAL-21). Stored in the DB settings table.</summary>
public sealed record PrintSettings(string ShopName, string Address, string Phone, string Paper, bool SilentPrintOnPost, string BackupFolder = "", bool SetupDone = false)
{
    public static readonly PrintSettings Default = new("العابد لقطع الغيار", "", "", "A5", false);
    public PaperKind PaperKind => Paper switch { "A4" => PaperKind.A4, "R80" => PaperKind.Receipt80, _ => PaperKind.A5 };
    public string Details => string.Join(" · ", new[] { Address, Phone }.Where(x => !string.IsNullOrWhiteSpace(x)));
}

public interface IPrintSettingsStore
{
    Task<PrintSettings> LoadAsync(CancellationToken ct = default);
    Task SaveAsync(PrintSettings settings, CancellationToken ct = default);
}

/// <summary>The current print settings for the whole app. Loaded at start; every change is saved first, then published.</summary>
public sealed class PrintSettingsState(IPrintSettingsStore store)
{
    public PrintSettings Current { get; private set; } = PrintSettings.Default;
    public event Action? Changed;
    public async Task LoadAsync() { Current = await store.LoadAsync(); Changed?.Invoke(); }
    public async Task UpdateAsync(PrintSettings s) { await store.SaveAsync(s); Current = s; Changed?.Invoke(); }
}

public sealed record PaperOption(string Key, string Label);

/// <summary>Settings screen, print section. One simple form: shop name, address, phone, default paper, silent print.</summary>
public partial class SettingsViewModel : ObservableObject
{
    private readonly PrintSettingsState state;
    public static IReadOnlyList<PaperOption> PaperOptions { get; } = [new("A5", "A5"), new("A4", "A4"), new("R80", "إيصال 80مم")];

    public SettingsViewModel(PrintSettingsState state)
    {
        this.state = state;
        Load(state.Current);
        state.Changed += () => Load(state.Current);
    }

    /// <summary>Set by the shell: opens the restore-backup screen.</summary>
    public Action? OpenRestoreRequested { get; set; }
    [CommunityToolkit.Mvvm.Input.RelayCommand] private void OpenRestore() => OpenRestoreRequested?.Invoke();

    [ObservableProperty] private string shopName = "";
    [ObservableProperty] private string address = "";
    [ObservableProperty] private string phone = "";
    [ObservableProperty] private string paperKey = "A5";
    [ObservableProperty] private bool silentPrintOnPost;
    [ObservableProperty] private string message = "";
    [ObservableProperty] private bool isError;

    // Stock tracking is always on (no selling what is not in stock); the old on/off toggle was removed.

    public async Task LoadAsync()
    {
        await Task.CompletedTask;
    }

    private void Load(PrintSettings s) { ShopName = s.ShopName; Address = s.Address; Phone = s.Phone; PaperKey = s.Paper; SilentPrintOnPost = s.SilentPrintOnPost; }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (string.IsNullOrWhiteSpace(ShopName)) { IsError = true; Message = "اكتب اسم المحل الأول، هو اللي بيظهر على الفاتورة."; return; }
        try
        {
            await state.UpdateAsync(state.Current with { ShopName = ShopName.Trim(), Address = Address.Trim(), Phone = Phone.Trim(), Paper = PaperKey, SilentPrintOnPost = SilentPrintOnPost });
            IsError = false; Message = "اتحفظت إعدادات الطباعة.";
        }
        catch (Exception ex) { IsError = true; Message = "الحفظ مقدرش يكمل" + Alabed.Presentation.Core.Returns.ReturnsText.Detail(ex.Message) + ". جرّب تاني."; }
    }
}
