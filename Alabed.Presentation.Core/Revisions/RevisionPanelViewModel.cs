using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Alabed.Presentation.Core.Revisions;

/// <summary>UI-side port. The real implementation is an adapter over the backend contract (not written yet); tests use a fake.
/// DiffAsync(number) compares revision <c>number</c> with the one before it; number 0 has no diff.</summary>
public interface IRevisionSource
{
    Task<IReadOnlyList<RevisionRow>> ListAsync(Guid invoiceId, CancellationToken ct = default);
    Task<RevisionDiff> DiffAsync(Guid invoiceId, int revisionNumber, CancellationToken ct = default);
}

/// <summary>Generic for sales and purchases: it only knows an invoice id and the port above.</summary>
public sealed partial class RevisionPanelViewModel(IRevisionSource source) : ObservableObject
{
    private Guid? invoiceId;
    private int loadToken;
    public IReadOnlyList<RevisionRow> Items { get; private set; } = [];
    [ObservableProperty] private RevisionRow? selected;
    [ObservableProperty] private RevisionDiff? diff;
    [ObservableProperty] private bool isExpanded;
    [ObservableProperty] private string message = "";
    [ObservableProperty] private bool isError;

    /// <summary>Shown only when at least one edit exists. The original (rev 0) alone is not a history worth a panel.</summary>
    public bool HasRevisions => Items.Count > 1;
    public bool HasDiff => Diff is not null;
    public string Header => HasRevisions ? $"سجل التعديلات ({Items.Count - 1})" : "سجل التعديلات";

    public async Task LoadAsync(Guid id)
    {
        var my = ++loadToken; invoiceId = id; Message = ""; IsError = false;
        try
        {
            var rows = await source.ListAsync(id);
            if (my != loadToken) return;                       // a newer invoice was opened meanwhile
            Items = rows.OrderBy(r => r.Number).ToList();
            Selected = null; Diff = null;
            OnPropertyChanged(nameof(Items)); OnPropertyChanged(nameof(HasRevisions)); OnPropertyChanged(nameof(Header));
            if (Items.Count > 1) Selected = Items[^1];        // newest edit is the useful default
        }
        catch (Exception)
        {
            if (my != loadToken) return;
            Items = []; Selected = null; Diff = null; IsError = true; Message = "مقدرتش أجيب سجل التعديلات. جرّب تفتح الفاتورة تاني.";
            OnPropertyChanged(nameof(Items)); OnPropertyChanged(nameof(HasRevisions)); OnPropertyChanged(nameof(Header));
        }
    }

    public void Clear() { loadToken++; invoiceId = null; Items = []; Selected = null; Diff = null; Message = ""; IsError = false; OnPropertyChanged(nameof(Items)); OnPropertyChanged(nameof(HasRevisions)); OnPropertyChanged(nameof(Header)); }

    partial void OnDiffChanged(RevisionDiff? value) => OnPropertyChanged(nameof(HasDiff));

    partial void OnSelectedChanged(RevisionRow? value) { _ = ShowDiffAsync(value); }

    private async Task ShowDiffAsync(RevisionRow? row)
    {
        var id = invoiceId; var my = loadToken;
        if (row is null || id is null || row.IsOriginal) { Diff = null; return; }
        try
        {
            var d = await source.DiffAsync(id.Value, row.Number);
            if (my != loadToken || Selected != row) return;    // stale answer
            Diff = d; IsError = false; Message = "";
        }
        catch (Exception)
        {
            if (my != loadToken || Selected != row) return;
            Diff = null; IsError = true; Message = "مقدرتش أعرض الفرق للتعديل ده.";
        }
    }

    [RelayCommand] private void Toggle() => IsExpanded = !IsExpanded;
}
