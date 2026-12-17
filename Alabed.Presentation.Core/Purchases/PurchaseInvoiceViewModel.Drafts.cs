using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Alabed.Domain.Common;
using Alabed.Grid;
using Alabed.Presentation.Core.Common;
using Alabed.Presentation.Core.Returns;
using Alabed.Presentation.Core.Sales;

namespace Alabed.Presentation.Core.Purchases;

public sealed record PurchaseDraftItem(Guid Id, string Text, bool IsCurrent);

/// <summary>Purchase drafts: same behaviour as the sales drafts. Save, update the same draft, list with a count, open, edit, delete. A draft needs a supplier because the record belongs to one.</summary>
public sealed partial class PurchaseInvoiceViewModel
{
    private Guid? currentDraftId;
    private string? savedSignature;
    private PurchaseDraftItem? pendingOpen;
    private const string DraftGone = "المسودة دي مش متاحة دلوقتي. ممكن يكون المورد أو صنف فيها اتمسح. جرّب تفتح مسودة تانية.";

    public ObservableCollection<PurchaseDraftItem> Drafts { get; } = new();
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DraftCountText)), NotifyPropertyChangedFor(nameof(HasDrafts))] private int draftCount;
    [ObservableProperty] private bool isDraftListOpen;
    [ObservableProperty] private PurchaseDraftItem? selectedDraft;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsNotConfirmingDeleteDraft))] private bool isConfirmingDeleteDraft;
    [ObservableProperty] private bool isConfirmingOpenDraft;
    public bool IsNotConfirmingDeleteDraft => !IsConfirmingDeleteDraft;
    public string DraftCountText => DraftCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
    public bool HasDrafts => DraftCount > 0;
    public bool IsDraft => currentDraftId is not null && PostedNumber is null;
    public string DraftBanner => IsDraft ? "مسودة محفوظة (لسه متترحلتش)" : "";

    private string Signature() => string.Join("|", new object?[] { Warehouse.Id, DateText.Trim(), SupplierId, SupplierInvoiceNumber.Trim(), Notes.Trim(), Shipping.Piastres, PaidText.Trim(), SelectedMethod?.Id }
        .Concat(Lines.Select(l => $"{l.Hit.ProductUnitId}:{l.Quantity.Thousandths}:{l.Cost.Piastres}")));

    /// <summary>True when the screen holds lines that are not saved anywhere yet.</summary>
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
                var text = $"مسودة {AppFormat.DateTime_(local)} · {b.SupplierName} · {b.LineCount} صنف · {Fmt.Money(b.Total)} ج · {Age(b.CreatedAt, now().ToUniversalTime())}";
                Drafts.Add(new PurchaseDraftItem(b.Id, text, b.Id == currentDraftId));
            }
            DraftCount = Drafts.Count;
        }
        catch (Exception) { /* the badge keeps its last value */ }
    }

    [RelayCommand]
    public async Task SaveDraftAsync()
    {
        if (PostedNumber is not null) { Report(true, "الفاتورة دي اترحّلت. مينفعش تتحفظ كمسودة."); return; }
        var problems = Validate().Where(p => !p.Contains("سعر الشراء")).ToList();   // a draft may still miss prices
        if (problems.Count > 0) { Report(true, string.Join(" ", problems)); return; }
        try
        {
            var sig = Signature();
            if (currentDraftId is not null && sig == savedSignature) { Report(false, "المسودة دي محفوظة قبل كده ومفيش فيها أي تغيير."); return; }
            autosave?.Invalidate(); if (autosave is not null) await autosave.WaitIdleAsync();   // a manual save never races an in-flight autosave
            if (currentDraftId is { } existing) { await gateway.UpdateDraftAsync(existing, BuildInput()); Report(false, "اتحدّثت المسودة المحفوظة (نفس المسودة، مش نسخة جديدة)."); }
            else { currentDraftId = await gateway.SaveDraftAsync(BuildInput()); Report(false, "اتحفظت كمسودة. تلاقيها في زر المسودات."); }
            savedSignature = sig; OnPropertyChanged(nameof(IsDraft)); OnPropertyChanged(nameof(DraftBanner));
            if (AutosaveStore is not null) { var snap = BuildAutosaveSnapshot(); await AutosaveStore.SaveAsync(AutosaveScreen, System.Text.Json.JsonSerializer.Serialize(snap)); lastAutosavedSignature = AutosaveSignature(snap); }
            await RefreshDraftsAsync();
        }
        catch (DomainException ex) { Report(true, ReturnsText.Arabic(ex.Message)); }
        catch (Exception) { Report(true, "المسودة ماتحفظتش. اتأكد من المورد والأصناف وجرّب تاني."); }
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
    public async Task OpenDraftAsync(PurchaseDraftItem? item)
    {
        item ??= SelectedDraft;
        if (item is null) { Report(true, "اختار مسودة من القايمة الأول."); return; }
        if (item.Id == currentDraftId && !HasUnsavedWork) { IsDraftListOpen = false; Report(false, "المسودة دي مفتوحة قدامك."); return; }
        if (HasUnsavedWork) { pendingOpen = item; IsConfirmingOpenDraft = true; Report(false, "في فاتورة شغالة لسه متحفظتش. تحفظها الأول، ولا تتجاهلها؟"); return; }
        IsConfirmingOpenDraft = false; pendingOpen = null;
        PurchaseDraftDetail d;
        try { d = await gateway.GetDraftAsync(item.Id); }
        catch (DomainException ex) { Report(true, ReturnsText.Arabic(ex.Message)); await RefreshDraftsAsync(); return; }
        catch (Exception) { Report(true, DraftGone); await RefreshDraftsAsync(); return; }
        NewInvoice();
        Warehouse.Restore(d.WarehouseId);
        DateText = AppFormat.Date(d.Date); if (d.Time is { } dt) TimeText = AppFormat.Time(dt); SupplierId = d.SupplierId; SupplierName = d.SupplierName;
        SupplierInvoiceNumber = d.SupplierInvoiceNumber; Notes = d.Notes;
        ShippingText = d.Shipping.IsPositive ? ScaledNumber.FormatPlain(d.Shipping.Piastres, 2, true) : "";
        foreach (var l in d.Lines)
        {
            var units = await search.UnitsOfProductAsync(l.ProductId);
            var hit = units.FirstOrDefault(u => u.ProductUnitId == l.ProductUnitId) ?? new ProductHit(l.ProductId, l.ProductUnitId, l.ProductName, "");
            var line = new PurchaseLineViewModel(hit)
            {
                QuantityText = ScaledNumber.FormatPlain(l.Quantity.Thousandths, 3, true),
                CostText = l.Price.IsPositive ? ScaledNumber.FormatPlain(l.Price.Piastres, 2, true) : ""
            };
            line.PropertyChanged += (_, _) => Recalc();
            Lines.Add(line);
        }
        for (var i = 0; i < Lines.Count; i++) Lines[i].Index = i + 1;
        currentDraftId = d.Id; Recalc(); savedSignature = Signature();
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
        if (IsError || HasUnsavedWork) return;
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
        catch (DomainException ex) { Report(true, ReturnsText.Arabic(ex.Message)); await RefreshDraftsAsync(); }
        catch (Exception) { Report(true, "المسودة دي مقدرتش تتمسح. جرّب تاني."); await RefreshDraftsAsync(); }
    }
}
