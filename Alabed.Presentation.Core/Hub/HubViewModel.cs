using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;

namespace Alabed.Presentation.Core.Hub;

/// <summary>One button on a hub. Available (optional) decides if it is shown right now, e.g. warehouse transfer only when stock tracking is on.</summary>
public sealed record HubEntry(string Title, string Hint, NavItem Target, Func<Task<bool>>? Available = null);

/// <summary>A small menu screen behind a bottom tab (المخزون, الحسابات): big buttons that open the real screens.</summary>
public sealed partial class HubViewModel
{
    public HubViewModel(string title, string subtitle, IReadOnlyList<HubEntry> entries)
    {
        Title = title; Subtitle = subtitle; Entries = entries;
        foreach (var e in entries.Where(e => e.Available is null)) Visible.Add(e);
    }
    public string Title { get; }
    public string Subtitle { get; }
    /// <summary>Every entry the hub can ever show.</summary>
    public IReadOnlyList<HubEntry> Entries { get; }
    /// <summary>The entries shown right now (refreshed every time the hub opens).</summary>
    public ObservableCollection<HubEntry> Visible { get; } = new();
    /// <summary>Set by the shell when the hub is opened.</summary>
    public Action<NavItem>? Navigate { get; set; }

    public async Task RefreshAsync()
    {
        var shown = new List<HubEntry>();
        foreach (var e in Entries)
        {
            var ok = true;
            if (e.Available is not null) { try { ok = await e.Available(); } catch (Exception) { ok = false; } }
            if (ok) shown.Add(e);
        }
        Visible.Clear(); foreach (var e in shown) Visible.Add(e);
    }

    [RelayCommand] private void Open(HubEntry? entry) { if (entry is not null) Navigate?.Invoke(entry.Target); }
}
