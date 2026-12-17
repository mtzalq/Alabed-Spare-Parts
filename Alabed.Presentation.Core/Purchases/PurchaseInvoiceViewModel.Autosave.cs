using System.ComponentModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Alabed.Presentation.Core.Common;
using Alabed.Presentation.Core.Sales;

namespace Alabed.Presentation.Core.Purchases;

/// <summary>
/// Lightweight draft autosave/restore for purchases (39696072), same model as the sales screen:
/// 3-second typing pause -> raw screen snapshot (header, committed lines with their raw typed texts,
/// the half-typed staging row); a screen bound to a saved draft updates it in place (the badge never
/// moves, 34720196); a never-saved screen lives in the snapshot only. Posting/deleting/starting over
/// invalidates pending saves so nothing posted or discarded comes back.
/// </summary>
public sealed partial class PurchaseInvoiceViewModel
{
    private const string AutosaveScreen = "purchase-invoice";
    private AutosaveScheduler? autosave;
    private string? lastAutosavedSignature;
    private bool suppressAutosaveTouch;
    private AutosaveSnapshot? pendingRestore;
    private Guid? pendingRestoreMethodId;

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
    [ObservableProperty] private bool isConfirmingRestore;

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(Message) or nameof(IsError) or nameof(AddLineTotalText)) return;
        AutosaveTouch();
    }

    private void AutosaveTouch()
    {
        if (AutosaveStore is null || suppressAutosaveTouch || PostedNumber is not null) return;
        Autosave.Touch();
    }

    private AutosaveSnapshot BuildAutosaveSnapshot() => new(
        AutosaveScreen, currentDraftId,
        DateText, TimeText,
        SupplierId, SupplierName,
        Lines.Select(l => new AutosaveLineSnapshot(l.Hit.ProductId, l.Hit.ProductUnitId, l.Hit.Name, l.Hit.UnitName,
            l.Quantity.Thousandths, l.Cost.Piastres, 0, l.QuantityText, l.CostText)).ToList(),
        pendingAdd is { } p ? new AutosaveStagedSnapshot(p.ProductId, p.ProductUnitId, p.Name, p.UnitName, AddQtyText, AddPriceText) : null,
        SearchText,
        SupplierInvoiceNumber: SupplierInvoiceNumber, Notes: Notes, ShippingText: ShippingText,
        PaidText: PaidText, PaymentMethodId: SelectedMethod?.Id,
        SavedAtUtc: DateTime.UtcNow, WarehouseId: Warehouse.Id);

    private static string AutosaveSignature(AutosaveSnapshot s) => string.Join("|", new object?[]
        { s.WarehouseId, s.DraftId, s.DateText, s.TimeText, s.PartyId, s.PartyName, s.SupplierInvoiceNumber, s.Notes, s.ShippingText, s.PaidText, s.PaymentMethodId, s.SearchText,
          s.Staged is null ? "" : $"{s.Staged.ProductUnitId}:{s.Staged.QtyText}:{s.Staged.PriceText}" }
        .Concat(s.Lines.Select(l => $"{l.ProductUnitId}:{l.QuantityText}:{l.PriceText}")));

    private async Task AutosaveSaveAsync(CancellationToken ct)
    {
        if (AutosaveStore is null || PostedNumber is not null) return;
        var snap = BuildAutosaveSnapshot();
        var sig = AutosaveSignature(snap);
        if (sig == lastAutosavedSignature) return;   // nothing changed since the last save: no write at all
        if (snap.Lines.Count == 0 && snap.Staged is null && snap.PartyId is null && snap.PaidText.Length == 0 && snap.SearchText.Length == 0 && snap.Notes.Length == 0)
        { AutosaveStore.Clear(AutosaveScreen); lastAutosavedSignature = sig; return; }   // an empty screen has nothing to recover
        // The bound draft updates in place (same identity, the badge/list never move) — but only while the screen is
        // still a valid document (a supplier is picked and at least one line is committed). An emptied or supplier-less
        // screen is raw state, not a document: skipping the update keeps routine autosave free of recurring validation
        // errors, and the raw snapshot below still carries the exact screen for recovery.
        if (currentDraftId is { } d && SupplierId is not null && snap.Lines.Count > 0)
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
        catch (JsonException) { AutosaveStore.Clear(AutosaveScreen); return; }
        if (snap is null || (snap.Lines.Count == 0 && snap.Staged is null && snap.PartyId is null && snap.SearchText.Length == 0))
        { AutosaveStore.Clear(AutosaveScreen); return; }
        pendingRestore = snap; IsConfirmingRestore = true;
        Report(false, "فيه شغل مش محفوظ من المرة اللي فاتت. ترجعه؟");
    }

    /// <summary>«رجّعه»: rebuild the exact screen state, raw texts included.</summary>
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
            DateText = snap.DateText; if (snap.TimeText.Length > 0) TimeText = snap.TimeText;
            SupplierId = snap.PartyId; SupplierName = snap.PartyName; SupplierSearch = snap.PartyName;
            SupplierInvoiceNumber = snap.SupplierInvoiceNumber; Notes = snap.Notes;
            ShippingText = snap.ShippingText; PaidText = snap.PaidText;
            pendingRestoreMethodId = snap.PaymentMethodId;
            ApplyRestoredPaymentMethod();
            foreach (var l in snap.Lines)
            {
                var units = await search.UnitsOfProductAsync(l.ProductId);
                var hit = units.FirstOrDefault(u => u.ProductUnitId == l.ProductUnitId) ?? new ProductHit(l.ProductId, l.ProductUnitId, l.ProductName, l.UnitName);
                var line = new PurchaseLineViewModel(hit) { QuantityText = l.QuantityText ?? "", CostText = l.PriceText ?? "" };
                line.PropertyChanged += (_, _) => Recalc();
                Lines.Add(line);
            }
            for (var i = 0; i < Lines.Count; i++) Lines[i].Index = i + 1;
            if (snap.Staged is { } st)
            {
                var units = await search.UnitsOfProductAsync(st.ProductId);
                var hit = units.FirstOrDefault(u => u.ProductUnitId == st.ProductUnitId) ?? new ProductHit(st.ProductId, st.ProductUnitId, st.ProductName, st.UnitName);
                pendingAdd = hit;
                PendingProductText = $"{hit.Name} ({hit.UnitName})";
                AddQtyText = st.QtyText; AddPriceText = st.PriceText;
                UpdateAddTotal();
            }
            SearchText = snap.SearchText;
            currentDraftId = snap.DraftId; savedSignature = Signature();
            lastAutosavedSignature = AutosaveSignature(BuildAutosaveSnapshot());
        }
        finally { suppressAutosaveTouch = false; }
        Recalc();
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

    /// <summary>The payment method list loads after the screen opens; a restored pick waits for it.</summary>
    private void ApplyRestoredPaymentMethod()
    {
        if (pendingRestoreMethodId is { } id && PaymentMethods.FirstOrDefault(m => m.Id == id) is { } m) { SelectedMethod = m; pendingRestoreMethodId = null; }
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
