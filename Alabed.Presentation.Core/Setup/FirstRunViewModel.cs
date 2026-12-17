using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Alabed.Presentation.Core.Settings;

namespace Alabed.Presentation.Core.Setup;

/// <summary>Host side of the wizard: finds the default printer and prints a test page. Windows only.</summary>
public interface IFirstRunHost
{
    string? DefaultPrinterName();
    void PrintTestPage(PrintSettings settings);
}

/// <summary>First-run wizard (SYS-13): one form, shop name, address, phone, paper, printer test and backup folder, then "ابدأ الشغل". Goal: first receipt in 5 minutes.</summary>
public sealed partial class FirstRunViewModel : ObservableObject
{
    private readonly PrintSettingsState state;
    private readonly IFirstRunHost host;
    public event Action? Completed;

    public FirstRunViewModel(PrintSettingsState state, IFirstRunHost host)
    {
        this.state = state; this.host = host;
        var s = state.Current;
        ShopName = s.ShopName == PrintSettings.Default.ShopName ? "" : s.ShopName; Address = s.Address; Phone = s.Phone; PaperKey = s.Paper; BackupFolder = s.BackupFolder;
        var printer = host.DefaultPrinterName();
        PrinterText = printer is null ? "مفيش طابعة افتراضية على الجهاز. وصّل طابعة واختارها كطابعة افتراضية من إعدادات ويندوز، أو كمّل وهتطبع بعدين."
                                      : "الطابعة اللي هتطبع عليها: " + printer;
    }

    public static IReadOnlyList<PaperOption> PaperOptions => SettingsViewModel.PaperOptions;
    [ObservableProperty] private string shopName = "";
    [ObservableProperty] private string address = "";
    [ObservableProperty] private string phone = "";
    [ObservableProperty] private string paperKey = "A5";
    [ObservableProperty] private string backupFolder = "";
    [ObservableProperty] private string printerText = "";
    // Stock tracking is always on; the wizard no longer asks about it.
    [ObservableProperty] private string message = "";
    [ObservableProperty] private bool isError;

    private void Report(bool error, string text) { IsError = error; Message = text; }
    private PrintSettings Draft() => state.Current with { ShopName = ShopName.Trim(), Address = Address.Trim(), Phone = Phone.Trim(), Paper = PaperKey, BackupFolder = BackupFolder.Trim() };

    [RelayCommand]
    public void TestPrint()
    {
        if (string.IsNullOrWhiteSpace(ShopName)) { Report(true, "اكتب اسم المحل الأول عشان يظهر على صفحة التجربة."); return; }
        try { host.PrintTestPage(Draft()); Report(false, "بعتنا صفحة التجربة للطابعة. لو خرجت سليمة بالعربي كمّل."); }
        catch (Exception ex) { Report(true, "صفحة التجربة مطبعتش" + Alabed.Presentation.Core.Returns.ReturnsText.Detail(ex.Message) + ". اتأكد إن الطابعة شغالة ومتوصلة، وجرّب تاني أو كمّل وظبطها بعدين من الإعدادات."); }
    }

    /// <summary>Null when the folder can be created and written to; otherwise an Arabic message.</summary>
    public static string? CheckFolder(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var probe = Path.Combine(folder, $".alabed-check-{Guid.NewGuid():N}");
            File.WriteAllText(probe, "ok"); File.Delete(probe);
            return null;
        }
        catch (Exception) { return "مقدرتش أكتب في فولدر النسخ الاحتياطي ده. اختار فولدر تاني (مثلا على فلاشة أو درايف تاني) أو سيبه فاضي."; }
    }

    [RelayCommand]
    public async Task FinishAsync()
    {
        if (string.IsNullOrWhiteSpace(ShopName)) { Report(true, "اكتب اسم المحل الأول، هو اللي بيظهر على الفاتورة."); return; }
        if (!string.IsNullOrWhiteSpace(BackupFolder) && CheckFolder(BackupFolder.Trim()) is { } bad) { Report(true, bad); return; }
        try { await state.UpdateAsync(Draft() with { SetupDone = true }); }
        catch (Exception ex) { Report(true, "الحفظ مقدرش يكمل" + Alabed.Presentation.Core.Returns.ReturnsText.Detail(ex.Message) + ". جرّب تاني."); return; }
        Report(false, "");
        Completed?.Invoke();
    }

    /// <summary>"بعدين": nothing is saved as done, so the wizard shows again next start.</summary>
    [RelayCommand] public void Skip() => Completed?.Invoke();
}
