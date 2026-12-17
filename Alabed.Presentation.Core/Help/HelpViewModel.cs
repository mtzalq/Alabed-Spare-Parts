using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Alabed.Presentation.Core.Help;

public sealed record ShortcutRow(string Key, string Title);

/// <summary>The F1 sheet is generated from the canonical key table, so an edit there shows on screen and on paper with no second list to update (T-SAL-23a).</summary>
public static class ShortcutSheet
{
    public static string KeyText(KeyBinding b)
    {
        var key = b.KeyName switch { "Return" => "Enter", "Escape" => "Esc", var k when k.Length == 2 && k[0] == 'D' && char.IsDigit(k[1]) => k[1..], var k => k };
        var mods = (b.Modifiers.HasFlag(Mods.Ctrl) ? "Ctrl+" : "") + (b.Modifiers.HasFlag(Mods.Alt) ? "Alt+" : "") + (b.Modifiers.HasFlag(Mods.Shift) ? "Shift+" : "");
        return mods + key;
    }

    public static IReadOnlyList<ShortcutRow> Rows(IEnumerable<KeyBinding>? table = null)
        => (table ?? KeyBindingTable.All).Select(b => new ShortcutRow(KeyText(b), b.TitleAr)).ToList();
}

/// <summary>Host side: sends the shortcut sheet to a printer (preview or dialog). Windows only.</summary>
public interface IHelpPrinter { void PrintShortcutSheet(IReadOnlyList<ShortcutRow> rows, string shopName); }

public sealed partial class HelpViewModel(IHelpPrinter? printer, Func<string>? shopName = null) : ObservableObject
{
    public IReadOnlyList<ShortcutRow> Rows { get; } = ShortcutSheet.Rows();
    [ObservableProperty] private string message = "";
    [ObservableProperty] private bool isError;

    [RelayCommand]
    public void Print()
    {
        if (printer is null) { IsError = true; Message = "الطباعة مش متاحة هنا."; return; }
        try { printer.PrintShortcutSheet(Rows, shopName?.Invoke() ?? ""); IsError = false; Message = ""; }
        catch (Exception ex) { IsError = true; Message = "ورقة الاختصارات مطبعتش" + Alabed.Presentation.Core.Returns.ReturnsText.Detail(ex.Message) + ". اتأكد إن الطابعة شغالة وجرّب تاني."; }
    }
}
