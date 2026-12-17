using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.Common;

namespace Alabed.Presentation.Core.Sales;

/// <summary>One line of the drafts list: a one-line brief of what the draft is.</summary>
public sealed record DraftItem(Guid Id, string Text, bool IsCurrent);

/// <summary>Drafts: save, update the same draft, list with a count, reopen, edit, delete. A draft has no number; it gets one when posted.</summary>
public sealed partial class SalesInvoiceViewModel
{
    private Guid? currentDraftId;
    private string? savedSignature;

    public ObservableCollection<DraftItem> Drafts { get; } = new();
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DraftCountText)), NotifyPropertyChangedFor(nameof(HasDrafts))] private int draftCount;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasDialog)), NotifyPropertyChangedFor(nameof(HasNoDialog))] private bool isDraftListOpen;
    [ObservableProperty] private DraftItem? selectedDraft;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsNotConfirmingDeleteDraft))] private bool isConfirmingDeleteDraft;
    public bool IsNotConfirmingDeleteDraft => !IsConfirmingDeleteDraft;
    /// <summary>Set while the screen asks what to do with unsaved lines before opening another draft.</summary>
    [ObservableProperty] private bool isConfirmingOpenDraft;
    private DraftItem? pendingOpen;
    private const string DraftGone = "المسودة دي مش متاحة دلوقتي. ممكن يكون العميل أو صنف فيها اتمسح. جرّب تفتح مسودة تانية.";
    public string DraftCountText => DraftCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
    public bool HasDrafts => DraftCount > 0;
    /// <summary>True while the screen shows a saved draft that is not posted.</summary>
    public bool IsDraft => currentDraftId is not null && PostedNumber is null;
    public string DraftBanner => IsDraft ? "مسودة محفوظة (لسه متترحلتش)" : "";

    /// <summary>Everything that makes two invoice screens the same, to know whether a save changed anything.</summary>
    private string Signature() => string.Join("|", new object?[] { Warehouse.Id, Date, CustomerId, DiscountMode, InvoiceDiscountPercentHundredths, InvoiceDiscountPiastres }
        .Concat(Lines.Select(l => $"{l.Hit.ProductUnitId}:{l.Quantity.Thousandths}:{l.Price.Piastres}:{l.DiscountPercentHundredths}")));

    /// <summary>True when the screen holds lines that are not saved anywhere yet (a new invoice, or a draft changed since its last save).</summary>
    public bool HasUnsavedWork => PostedNumber is null && Lines.Count > 0 && (currentDraftId is null || Signature() != savedSignature);

    private static string Age(DateTime createdAt, DateTime nowUtc)
    {
        var d = nowUtc - createdAt;
        if (d.TotalMinutes < 1) return "من لحظات";
        if (d.TotalMinutes < 60) return $"من {(int)d.TotalMinutes} دقيقة";
        if (d.TotalHours < 24) return $"من {(int)d.TotalHours} ساعة";
        return $"من {(int)d.TotalDays} يوم";
    }

    public async Task RefreshDraftsAsync()
    {
        try
        {
            var list = await gateway.ListDraftsAsync();
            Drafts.Clear();
            foreach (var b in list)
            {
                var local = DateTime.SpecifyKind(b.CreatedAt, DateTimeKind.Utc).ToLocalTime();
                var text = $"مسودة {AppFormat.DateTime_(local)} · {b.CustomerName} · {b.LineCount} صنف · {Fmt.Money(b.Total)} ج · {Age(b.CreatedAt, now().ToUniversalTime())}";
                Drafts.Add(new DraftItem(b.Id, text, b.Id == currentDraftId));
            }
            DraftCount = Drafts.Count;
        }
        catch (Exception) { /* the badge keeps its last value */ }
    }

    [RelayCommand]
    public async Task ToggleDraftListAsync()
    {
        IsConfirmingDeleteDraft = false; IsConfirmingOpenDraft = false; pendingOpen = null;
        if (!IsDraftListOpen) await RefreshDraftsAsync();
        IsDraftListOpen = !IsDraftListOpen;
        if (IsDraftListOpen && Drafts.Count == 0) Report(false, "مفيش مسودات محفوظة.");
    }

    [RelayCommand]
    public async Task OpenDraftAsync(DraftItem? item)
    {
        item ??= SelectedDraft;
        if (item is null) { Report(true, "اختار مسودة من القايمة الأول."); return; }
        if (item.Id == currentDraftId && !HasUnsavedWork) { IsDraftListOpen = false; Report(false, "المسودة دي مفتوحة قدامك."); return; }
        if (HasUnsavedWork) { pendingOpen = item; IsConfirmingOpenDraft = true; Report(false, "في فاتورة شغالة لسه متحفظتش. تحفظها الأول، ولا تتجاهلها؟"); return; }
        IsConfirmingOpenDraft = false; pendingOpen = null;
        DraftDetail d;
        try { d = await gateway.GetDraftAsync(item.Id); }
        catch (DomainException ex) { Report(true, Returns.ReturnsText.Arabic(ex.Message)); await RefreshDraftsAsync(); return; }
        catch (Exception) { Report(true, DraftGone); await RefreshDraftsAsync(); return; }
        NewInvoice();
        Warehouse.Restore(d.WarehouseId);
        Date = d.Date; if (d.Time is { } dt) TimeText = Alabed.Presentation.Core.Common.AppFormat.Time(dt); CustomerId = d.CustomerId; pickedCustomerName = d.CustomerName; OnPropertyChanged(nameof(CustomerName));
        if (d.InvoiceDiscountAmountPiastres > 0) { DiscountMode = InvoiceDiscountMode.Amount; InvoiceDiscountPiastres = d.InvoiceDiscountAmountPiastres; IsDiscountOpen = true; }
        else if (d.InvoiceDiscountPercentHundredths > 0) { DiscountMode = InvoiceDiscountMode.Percent; InvoiceDiscountPercentHundredths = d.InvoiceDiscountPercentHundredths; IsDiscountOpen = true; }
        foreach (var l in d.Lines)
        {
            var units = await search.UnitsOfProductAsync(l.ProductId);
            var hit = units.FirstOrDefault(u => u.ProductUnitId == l.ProductUnitId) ?? new ProductHit(l.ProductId, l.ProductUnitId, l.ProductName, "");
            Lines.Add(new SalesLineViewModel(hit, units.Count > 0 ? units : [hit], l.Quantity, l.Price) { DiscountPercentHundredths = l.DiscountPercentHundredths });
        }
        currentDraftId = d.Id; savedSignature = Signature();
        OnPropertyChanged(nameof(IsDraft)); OnPropertyChanged(nameof(DraftBanner));
        IsDraftListOpen = false;
        await RefreshDraftsAsync();
        Report(false, "اتفتحت المسودة. تقدر تعدّل وتحفظ تاني أو ترحّل.");
    }

    [RelayCommand]
    private async Task SaveThenOpenDraftAsync()
    {
        var target = pendingOpen; if (target is null) return;
        await SaveDraftAsync();
        if (IsError || HasUnsavedWork) return;      // the save failed or was refused: stay here, nothing is lost
        await OpenDraftAsync(target);
    }

    [RelayCommand]
    private async Task DiscardThenOpenDraftAsync()
    {
        var target = pendingOpen; if (target is null) return;
        IsConfirmingOpenDraft = false; pendingOpen = null;
        NewInvoice();
        await OpenDraftAsync(target);
    }

    [RelayCommand] private void CancelOpenDraft() { IsConfirmingOpenDraft = false; pendingOpen = null; }

    [RelayCommand]
    private void AskDeleteDraft()
    {
        if ((SelectedDraft ?? Drafts.FirstOrDefault(x => x.IsCurrent)) is null) { Report(true, "اختار المسودة اللي عايز تمسحها."); return; }
        IsConfirmingDeleteDraft = true;
    }
    [RelayCommand] private void CancelDeleteDraft() => IsConfirmingDeleteDraft = false;

    [RelayCommand]
    private async Task ConfirmDeleteDraftAsync()
    {
        var item = SelectedDraft ?? Drafts.FirstOrDefault(x => x.IsCurrent);
        IsConfirmingDeleteDraft = false;
        if (item is null) return;
        try
        {
            autosave?.Invalidate(); if (autosave is not null) await autosave.WaitIdleAsync();   // a pending autosave never brings a deleted draft back
            await gateway.DeleteDraftAsync(item.Id);
            if (item.Id == currentDraftId) NewInvoice();
            await RefreshDraftsAsync();
            Report(false, "اتمسحت المسودة.");
        }
        catch (DomainException ex) { Report(true, Returns.ReturnsText.Arabic(ex.Message)); await RefreshDraftsAsync(); }
        catch (Exception) { Report(true, "المسودة دي مقدرتش تتمسح. جرّب تاني."); await RefreshDraftsAsync(); }
    }
}
