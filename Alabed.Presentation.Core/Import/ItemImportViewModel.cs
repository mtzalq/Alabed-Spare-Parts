using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.Returns;

namespace Alabed.Presentation.Core.Import;

public interface IItemImportGateway
{
    /// <summary>Reads the first name column of a txt, csv or xlsx file. Throws DomainException (Arabic) when the file can't be read.</summary>
    Task<IReadOnlyList<string>> ReadRowsAsync(string path, CancellationToken ct = default);
    /// <summary>Names already in the shop (whitespace-collapsed).</summary>
    Task<IReadOnlySet<string>> ExistingNamesAsync(CancellationToken ct = default);
    /// <summary>Adds the names as new items: no price, no stock. Returns how many were added.</summary>
    Task<int> ImportAsync(IReadOnlyList<string> names, CancellationToken ct = default);
}

/// <summary>Host side: the Windows file-open dialog.</summary>
public interface IItemsFilePicker { string? PickItemsFile(); }

/// <summary>DEF-108: import the shop's item names from a file. Pick, preview, confirm, import. Names only: prices and stock are filled later.</summary>
public sealed partial class ItemImportViewModel(IItemImportGateway gateway, IItemsFilePicker? picker = null) : ObservableObject, IShortcutTarget
{
    /// <summary>Esc closes an open confirm. Nothing else is handled here.</summary>
    public bool HandleAction(string actionId)
    {
        if (actionId != "cancel") return false;
        if (IsConfirming) { CancelConfirm(); return true; }
        return false;
    }

    private List<string> toAdd = new();
    public ObservableCollection<string> Sample { get; } = new();

    [ObservableProperty] private string fileName = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPreview))] private string previewText = "";
    [ObservableProperty] private string message = "";
    [ObservableProperty] private bool isError;
    [ObservableProperty] private bool isConfirming;
    [ObservableProperty] private bool isDone;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanAskConfirm))] private int newCount;
    public bool HasPreview => PreviewText.Length > 0;
    public bool CanAskConfirm => NewCount > 0 && !IsDone;

    private void Report(bool error, string text) { IsError = error; Message = text; }

    [RelayCommand]
    public async Task PickFileAsync()
    {
        var path = picker?.PickItemsFile();
        if (string.IsNullOrWhiteSpace(path)) return;
        await PreviewFileAsync(path);
    }

    private static readonly string[] HeaderNames = ["name", "item", "items", "الاسم", "اسم الصنف", "اسم", "الصنف", "الأصناف", "الاصناف", "اسماء الاصناف", "أسماء الأصناف"];

    public async Task PreviewFileAsync(string path)
    {
        IsConfirming = false; IsDone = false; Sample.Clear(); NewCount = 0; PreviewText = ""; toAdd = new();
        FileName = Path.GetFileName(path);
        IReadOnlyList<string> rows; IReadOnlySet<string> existing;
        try { rows = await gateway.ReadRowsAsync(path); existing = await gateway.ExistingNamesAsync(); }
        catch (DomainException ex) { Report(true, ReturnsText.Arabic(ex.Message)); return; }
        catch (Exception) { Report(true, "مقدرتش أقرا الملف ده. اتأكد إنه txt أو csv أو xlsx وإنه مش مفتوح في برنامج تاني."); return; }

        var list = rows.ToList();
        if (list.Count > 0 && HeaderNames.Contains(Collapse(list[0]), StringComparer.OrdinalIgnoreCase)) list.RemoveAt(0);
        totalRows = list.Count;
        var blank = list.Count(r => Collapse(r).Length == 0);
        var result = ItemImporter.Import(list);
        var unique = result.Items.Count;
        var duplicates = list.Count - blank - unique;
        var already = result.Items.Count(i => existing.Contains(i.Name));
        toAdd = result.Items.Where(i => !existing.Contains(i.Name)).Select(i => i.Name).ToList();
        NewCount = toAdd.Count;
        foreach (var n in toAdd.Take(8)) Sample.Add(n);
        if (unique == 0) { Report(true, "الملف مفيهوش أسماء أصناف. لازم الأسماء تبقى في أول عمود."); return; }
        var lines = new List<string> { $"الملف فيه {unique} صنف مختلف." };
        if (duplicates > 0) lines.Add($"{duplicates} سطر مكرر هيتدمج في صنف واحد.");
        if (blank > 0) lines.Add($"{blank} سطر فاضي هيتخطّى.");
        if (already > 0) lines.Add($"{already} صنف موجود عندك أصلا ومش هيتضاف تاني.");
        lines.Add(toAdd.Count > 0 ? $"اللي هيتضاف: {toAdd.Count} صنف جديد." : "مفيش صنف جديد يتضاف.");
        if (result.Suggestions.Count > 0) lines.Add($"فيه {result.Suggestions.Count} اسم قريب من اسم تاني في الإملاء (زي ا / أ). هيتضافوا منفصلين، راجعهم بعد كده.");
        PreviewText = string.Join(" ", lines);
        Report(false, toAdd.Count > 0 ? "راجع الأمثلة تحت، ولو تمام دوس \"استورد\"." : "");
    }

    [RelayCommand]
    private void AskConfirm()
    {
        if (!CanAskConfirm) return;
        IsConfirming = true;
        Report(false, $"هتضيف {NewCount} صنف باسمهم بس، من غير سعر ولا كمية. تمام؟");
    }

    [RelayCommand]
    private void CancelConfirm() { IsConfirming = false; Report(false, "ما اتضافش حاجة."); }

    [RelayCommand]
    public async Task ConfirmImportAsync()
    {
        if (!IsConfirming || IsDone || toAdd.Count == 0) return;
        IsConfirming = false;
        try
        {
            var added = await gateway.ImportAsync(toAdd);
            IsDone = true; OnPropertyChanged(nameof(CanAskConfirm));
            var skipped = Math.Max(0, totalRows - added);
            Report(false, $"اتضاف {added} صنف وتخطّى {skipped}. الأسعار لسه فاضية: افتح كل صنف من \"الأصناف\" واكتب سعر البيع، وسجّل الكميات من الجرد أو فاتورة شراء.");
        }
        catch (DomainException ex) { Report(true, ReturnsText.Arabic(ex.Message) + " ما اتضافش حاجة."); }
        catch (Exception) { Report(true, "ما اتضافش حاجة. الاستيراد وقف قبل ما يخلص. جرّب تاني، ولو فضل كده ابعت الملف لـ" + Setup.SupportContact.Name + "."); }
    }

    private int totalRows;

    private static string Collapse(string s) => string.Join(' ', (s ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
