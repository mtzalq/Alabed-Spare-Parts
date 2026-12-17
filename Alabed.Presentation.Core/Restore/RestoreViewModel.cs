using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Alabed.Presentation.Core.Restore;

/// <summary>One backup file in the backup folder.</summary>
public sealed record BackupEntry(string Path, string Name, DateTime CreatedAt, long SizeBytes)
{
    public string Display => $"{Common.AppFormat.DateTime_(CreatedAt)}  ({SizeText})";
    public string SizeText => SizeBytes >= 1024 * 1024 ? $"{(SizeBytes / (1024.0 * 1024)).ToString("0.#", CultureInfo.InvariantCulture)} ميجا" : $"{Math.Max(1, SizeBytes / 1024)} كيلو";
}

public interface IBackupCatalog
{
    /// <summary>The folder the close-time backups go to.</summary>
    Task<string> FolderAsync();
    /// <summary>Backups in that folder, newest first.</summary>
    Task<IReadOnlyList<BackupEntry>> ListAsync();
}

/// <param name="Ok">False when nothing was replaced (the current data is untouched).</param>
/// <param name="SafetyCopy">Where the data that was current before the restore was kept.</param>
public sealed record RestoreOutcome(bool Ok, string? SafetyCopy, string Message);

/// <summary>Restore needs the app's database closed: the host closes it, restores, and later starts the app again.</summary>
public interface IRestoreHost
{
    Task<RestoreOutcome> RestoreAsync(string backupPath);
    void Restart();
}

/// <summary>Restore a backup (SYS-08): list, pick, confirm in plain Arabic, restore, show where the safety copy went, restart.</summary>
public sealed partial class RestoreViewModel(IBackupCatalog catalog, IRestoreHost host, bool isTraining = false) : ObservableObject, IShortcutTarget
{
    /// <summary>Esc closes an open confirm. Nothing else is handled here.</summary>
    public bool HandleAction(string actionId)
    {
        if (actionId != "cancel") return false;
        if (IsConfirming) { Cancel(); return true; }
        return false;
    }

    public ObservableCollection<BackupEntry> Backups { get; } = [];
    [ObservableProperty] private BackupEntry? selected;
    [ObservableProperty] private string folderText = "";
    [ObservableProperty] private string message = "";
    [ObservableProperty] private bool isError;
    [ObservableProperty] private bool isConfirming;
    [ObservableProperty] private string confirmText = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanPick))] private bool isDone;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanPick))] private bool isBusy;
    public bool CanPick => !IsDone && !IsBusy;

    private void Report(bool error, string text) { IsError = error; Message = text; }

    public async Task LoadAsync()
    {
        if (IsDone) return;
        IsConfirming = false; Backups.Clear();
        if (isTraining) { Report(true, "الاسترجاع مش متاح في وضع التدريب. اخرج من وضع التدريب الأول."); return; }
        FolderText = await catalog.FolderAsync();
        foreach (var b in await catalog.ListAsync()) Backups.Add(b);
        Selected = Backups.FirstOrDefault();
        if (Backups.Count == 0) Report(true, $"مفيش نسخ احتياطية في المجلد ده: {FolderText}");
        else Report(false, "اختار النسخة اللي عايز ترجّعها، وبعدين اضغط \"استرجع\".");
    }

    [RelayCommand]
    public void Ask()
    {
        if (isTraining || !CanPick) return;
        if (Selected is null) { Report(true, "اختار نسخة من القايمة الأول."); return; }
        ConfirmText = $"هيتم استبدال البيانات الحالية بالنسخة دي، وهنحتفظ بنسخة من الحالية.\nالنسخة: {Selected.Display}\nالبرنامج هيتقفل ويتفتح من جديد. تكمّل؟";
        IsConfirming = true; Report(false, "");
    }

    [RelayCommand] public void Cancel() { IsConfirming = false; Report(false, ""); }

    [RelayCommand]
    public async Task ConfirmAsync()
    {
        if (!IsConfirming || Selected is null || IsBusy || isTraining) return;
        IsConfirming = false; IsBusy = true;
        try
        {
            var r = await host.RestoreAsync(Selected.Path);
            if (r.Ok)
            {
                IsDone = true;
                Report(false, r.SafetyCopy is null
                    ? "اتسترجعت النسخة. اضغط \"افتح البرنامج من جديد\"."
                    : $"اتسترجعت النسخة. البيانات اللي كانت قبل كده اتحفظت في: {r.SafetyCopy}\nاضغط \"افتح البرنامج من جديد\".");
            }
            else { IsDone = true; Report(true, r.Message + "\nبياناتك الحالية زي ما هي. اضغط \"افتح البرنامج من جديد\"."); }
        }
        finally { IsBusy = false; }
    }

    [RelayCommand] public void Restart() => host.Restart();
}
