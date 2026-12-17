using System.ComponentModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.Common;

namespace Alabed.Presentation.Core.Sales;

/// <summary>
/// Lightweight draft autosave/restore (39696072): after a 3-second typing pause the raw screen state —
/// header, committed lines, the half-typed staging row, the search box — is written to a local snapshot,
/// and a screen bound to a saved draft updates that draft in place (no new list entry, the badge never
/// moves: the counter is +1 only for a save the user asks for himself, 34720196). A screen never saved
/// manually goes to the snapshot only (the "unsaved work" slot), never to the drafts list.
/// Posting, deleting or starting over invalidates pending saves so nothing posted or discarded comes back.
/// On open, a found snapshot asks «فيه شغل مش محفوظ من المرة اللي فاتت، ترجعه؟».
/// </summary>
public sealed partial class SalesInvoiceViewModel
{
    private const string AutosaveScreen = "sales-invoice";
    private AutosaveScheduler? autosave;
    private string? lastAutosavedSignature;
    private bool suppressAutosaveTouch;
    private AutosaveSnapshot? pendingRestore;

    /// <summary>The snapshot store; null in tests that do not exercise autosave.</summary>
    public IAutosaveStore? AutosaveStore { get; set; }
    /// <summary>Debounce of the autosave; tests shorten it.</summary>
    public TimeSpan AutosaveDebounce { get => Autosave.Debounce; set => Autosave.Debounce = value; }
    private bool warehouseAutosaveHook;
    private AutosaveScheduler Autosave { get {
        if (!warehouseAutosaveHook) { warehouseAutosaveHook = true; Warehouse.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(Warehouse.Selected)) AutosaveTouch(); }; }
        return autosave ??= new AutosaveScheduler(AutosaveSaveAsync);
    } }

    /// <summary>True while the screen asks whether to bring back last time's unsaved work.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasDialog)), NotifyPropertyChangedFor(nameof(HasNoDialog))]
    private bool isConfirmingRestore;

    /// <summary>Any content edit rearms the debounce. Status/derived fields are excluded; totals change with content anyway.</summary>
    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(StatusMessage) or nameof(IsError) or nameof(AddLineTotalText) or nameof(PickedBalanceText)) return;
        AutosaveTouch();
    }

    private void AutosaveTouch()
    {
        if (AutosaveStore is null || suppressAutosaveTouch || PostedNumber is not null) return;
        Autosave.Touch();
    }

    private AutosaveSnapshot BuildAutosaveSnapshot() => new(
        AutosaveScreen, currentDraftId,
        AppFormat.Date(Date), TimeText,
        CustomerId, CustomerName,
        Lines.Select(l => new AutosaveLineSnapshot(l.Hit.ProductId, l.Hit.ProductUnitId, l.Hit.Name, l.Hit.UnitName,
            l.Quantity.Thousandths, l.Price.Piastres, l.DiscountPercentHundredths, null, null)).ToList(),
        pendingAdd is { } p ? new AutosaveStagedSnapshot(p.ProductId, p.ProductUnitId, p.Name, p.UnitName, AddQtyText, AddPriceText) : null,
        SearchText,
        (int)DiscountMode, InvoiceDiscountPercentHundredths, InvoiceDiscountPiastres, ReceivedText,
        SavedAtUtc: DateTime.UtcNow, WarehouseId: Warehouse.Id);

    /// <summary>Every snapshotted field, joined: a save writes only when this changed (idle = zero writes).</summary>
    private string AutosaveSignature(AutosaveSnapshot s) => string.Join("|", new object?[]
        { s.WarehouseId, s.DraftId, s.DateText, s.TimeText, s.PartyId, s.PartyName, s.DiscountMode, s.DiscountPercentHundredths, s.DiscountPiastres, s.ReceivedText, s.SearchText,
          s.Staged is null ? "" : $"{s.Staged.ProductUnitId}:{s.Staged.QtyText}:{s.Staged.PriceText}" }
        .Concat(s.Lines.Select(l => $"{l.ProductUnitId}:{l.QuantityThousandths}:{l.PricePiastres}:{l.DiscountPercentHundredths}")));

    private async Task AutosaveSaveAsync(CancellationToken ct)
    {
        if (AutosaveStore is null || PostedNumber is not null) return;
        var snap = BuildAutosaveSnapshot();
        var sig = AutosaveSignature(snap);
        if (sig == lastAutosavedSignature) return;   // nothing changed since the last save: no write at all
        if (snap.Lines.Count == 0 && snap.Staged is null && snap.PartyId is null && snap.ReceivedText.Length == 0 && snap.SearchText.Length == 0)
        { AutosaveStore.Clear(AutosaveScreen); lastAutosavedSignature = sig; return; }   // an empty screen has nothing to recover
        // The bound draft updates in place (same identity, badge untouched) — but only while the screen is still a valid
        // document. An emptied screen is raw state, not a document: skipping the update here keeps routine autosave from
        // throwing recurring validation errors, and the raw snapshot below still carries the exact screen for recovery.
        if (currentDraftId is { } d && snap.Lines.Count > 0)
        {
            try { await gateway.UpdateDraftAsync(d, BuildInput()); }
            catch (Exception) { Report(false, "آخر تعديلات محفوظة محليًا، والمسودة هتتحدث مع أي تغيير."); }   // recovery never depends on document validation
        }
        await AutosaveStore.SaveAsync(AutosaveScreen, JsonSerializer.Serialize(snap), ct);
        lastAutosavedSignature = sig;
    }

    /// <summary>Called when the screen opens: if last time left unsaved work, ask whether to bring it back.</summary>
    public async Task OfferAutosaveRestoreAsync()
    {
        if (AutosaveStore is null || Lines.Count > 0 || PostedNumber is not null) return;
        string? json;
        try { json = await AutosaveStore.LoadAsync(AutosaveScreen); } catch (Exception) { return; }
        if (string.IsNullOrWhiteSpace(json)) return;
        AutosaveSnapshot? snap = null;
        try { snap = JsonSerializer.Deserialize<AutosaveSnapshot>(json); }
        catch (JsonException) { AutosaveStore.Clear(AutosaveScreen); return; }   // not our file anymore: drop it
        if (snap is null || (snap.Lines.Count == 0 && snap.Staged is null && snap.PartyId is null && snap.SearchText.Length == 0))
        { AutosaveStore.Clear(AutosaveScreen); return; }
        pendingRestore = snap; IsConfirmingRestore = true;
        Report(false, "فيه شغل مش محفوظ من المرة اللي فاتت. ترجعه؟");
    }

    /// <summary>«رجّعه»: rebuild the exact screen state, including the half-typed staging row.</summary>
    [RelayCommand]
    private async Task RestoreAutosaveAsync()
    {
        var snap = pendingRestore; if (snap is null) return;
        pendingRestore = null; IsConfirmingRestore = false;
        suppressAutosaveTouch = true;
        try
        {
            NewInvoice();
            Warehouse.Restore(snap.WarehouseId);
            if (AppFormat.TryParseDate(snap.DateText, out var d)) Date = d;
            if (snap.TimeText.Length > 0) TimeText = snap.TimeText;
            CustomerId = snap.PartyId; pickedCustomerName = snap.PartyName; OnPropertyChanged(nameof(CustomerName));
            DiscountMode = (InvoiceDiscountMode)snap.DiscountMode;
            InvoiceDiscountPercentHundredths = snap.DiscountPercentHundredths; InvoiceDiscountPiastres = snap.DiscountPiastres;
            if (snap.DiscountPiastres > 0 || snap.DiscountPercentHundredths > 0) IsDiscountOpen = true;
            ReceivedText = snap.ReceivedText;
            foreach (var l in snap.Lines)
            {
                var units = await search.UnitsOfProductAsync(l.ProductId);
                var hit = units.FirstOrDefault(u => u.ProductUnitId == l.ProductUnitId) ?? new ProductHit(l.ProductId, l.ProductUnitId, l.ProductName, l.UnitName);
                Lines.Add(new SalesLineViewModel(hit, units.Count > 0 ? units : [hit], Quantity.FromThousandths(l.QuantityThousandths), Money.FromPiastres(l.PricePiastres))
                    { DiscountPercentHundredths = l.DiscountPercentHundredths });
            }
            if (snap.Staged is { } st)
            {
                var units = await search.UnitsOfProductAsync(st.ProductId);
                var hit = units.FirstOrDefault(u => u.ProductUnitId == st.ProductUnitId) ?? new ProductHit(st.ProductId, st.ProductUnitId, st.ProductName, st.UnitName);
                pendingAdd = hit; pendingUnits = units.Count > 0 ? units : [hit];
                PendingProductText = $"{hit.Name} ({hit.UnitName})";
                AddQtyText = st.QtyText; AddPriceText = st.PriceText;
                UpdateAddTotal();
            }
            SearchText = snap.SearchText;
            currentDraftId = snap.DraftId; savedSignature = Signature();
            lastAutosavedSignature = AutosaveSignature(BuildAutosaveSnapshot());
        }
        finally { suppressAutosaveTouch = false; }
        OnPropertyChanged(nameof(IsDraft)); OnPropertyChanged(nameof(DraftBanner));
        Report(false, snap.DraftId is null ? "رجعنا الشغل اللي مكانش محفوظ. راجعه وكمل عادي." : "رجعنا آخر حالة وصلت ليها المسودة.");
    }

    /// <summary>«تجاهله»: the unsaved work is dropped for good.</summary>
    [RelayCommand]
    private void DiscardAutosave()
    {
        pendingRestore = null; IsConfirmingRestore = false;
        AutosaveStore?.Clear(AutosaveScreen);
        Report(false, "");
    }

    /// <summary>Posting, deleting, a manual save or starting over: pending autosaves die, in-flight ones abort, the snapshot goes.</summary>
    private void InvalidateAutosave(bool clearSnapshot)
    {
        autosave?.Invalidate();
        if (clearSnapshot && AutosaveStore is { } store)
        {
            lastAutosavedSignature = null;
            _ = ClearSnapshotWhenIdleAsync(store);
        }
    }

    /// <summary>The clear waits its turn behind any in-flight save, so the file cannot be rewritten after it.</summary>
    private async Task ClearSnapshotWhenIdleAsync(IAutosaveStore store)
    {
        if (autosave is not null) await autosave.WaitIdleAsync();
        store.Clear(AutosaveScreen);
    }

    /// <summary>Normal exit: one last save now if anything changed. A failure throws so the shell can warn.</summary>
    public async Task FlushAutosaveAsync()
    {
        if (AutosaveStore is null || PostedNumber is not null) return;
        if (autosave is null) return;
        await autosave.FlushAsync();
    }
}
