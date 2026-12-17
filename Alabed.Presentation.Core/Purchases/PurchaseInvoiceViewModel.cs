using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Alabed.Application;
using Alabed.Domain.Common;
using Alabed.Grid;
using Alabed.Presentation.Core.Parties;
using Alabed.Presentation.Core.Returns;
using Alabed.Presentation.Core.Sales;
using Alabed.Printing;

namespace Alabed.Presentation.Core.Purchases;

/// <param name="PaymentProblem">Set when the invoice posted but the payment to the supplier could not be recorded.</param>
public sealed record PurchasePosted(Guid InvoiceId, string Number, string? PaymentProblem);

public interface IPurchaseInvoiceGateway
{
    Task<IReadOnlyList<PaymentMethodOption>> PaymentMethodsAsync(CancellationToken ct = default);
    /// <summary>Saves, posts and (when paidPounds is above zero) records the payment to the supplier against this invoice. The main warehouse is sent when stock tracking is on.</summary>
    Task<PurchasePosted> PostAsync(CreatePurchaseInvoiceInput input, decimal paidPounds, Guid? paymentMethodId, CancellationToken ct = default);

    // ---- drafts (A2): one draft = one saved invoice with no number until it is posted ----
    Task<Guid> SaveDraftAsync(CreatePurchaseInvoiceInput input, CancellationToken ct = default) => throw new NotSupportedException();
    Task<Guid> UpdateDraftAsync(Guid id, CreatePurchaseInvoiceInput input, CancellationToken ct = default) => throw new NotSupportedException();
    Task<IReadOnlyList<PurchaseDraftBrief>> ListDraftsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<PurchaseDraftBrief>>([]);
    Task<PurchaseDraftDetail> GetDraftAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
    Task DeleteDraftAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
    /// <summary>Updates the draft with the screen's latest values, posts it (same record, no copy), then records the payment.</summary>
    Task<PurchasePosted> PostDraftAsync(Guid draftId, CreatePurchaseInvoiceInput input, decimal paidPounds, Guid? paymentMethodId, CancellationToken ct = default) => throw new NotSupportedException();
    /// <summary>PO-20/21: void the posted invoice with a written reason; the original stays visible and the movements are reversed.</summary>
    Task VoidAsync(Guid invoiceId, string reason, CancellationToken ct = default) => throw new NotSupportedException();
    /// <summary>C2 purchase side: void the invoice together with the supplier payments allocated to it. Never a silent fallback.</summary>
    Task VoidInvoiceWithPaymentsAsync(Guid invoiceId, string reason, CancellationToken ct = default) => throw new NotSupportedException();
    /// <summary>E (purchases): the supplier's latest posted purchase invoices, newest first.</summary>
    Task<IReadOnlyList<SupplierBriefRow>> SupplierBriefAsync(Guid supplierId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<SupplierBriefRow>>([]);
    /// <summary>E (purchases): a print model of an old posted purchase invoice, previewed from the brief. Null when the invoice is gone or still a draft.</summary>
    Task<InvoicePrintModel?> BuildPostedPrintModelAsync(Guid invoiceId, CancellationToken ct = default) => Task.FromResult<InvoicePrintModel?>(null);
    /// <summary>The supplier's ledger balance (positive = he owes us). Null when the gateway cannot tell.</summary>
    Task<Money?> GetSupplierBalanceAsync(Guid supplierId, CancellationToken ct = default) => Task.FromResult<Money?>(null);
    // ---- posted-invoice edit with revisions (backend v18) ----
    Task<Alabed.Application.Services.EditEligibility> CanEditAsync(Guid invoiceId, CancellationToken ct = default) => throw new NotSupportedException();
    Task<PostedPurchaseForEditData> LoadPostedForEditAsync(Guid invoiceId, CancellationToken ct = default) => throw new NotSupportedException();
    /// <summary>E3: last edit of a posted purchase invoice ("معدّلة" on the print and in the lists). Null = never edited.</summary>
    Task<DateTime?> GetEditMarkAsync(Guid invoiceId, CancellationToken ct = default) => Task.FromResult<DateTime?>(null);
    Task<Alabed.Application.Services.PostedEditOutcome> EditPostedAsync(Guid invoiceId, EditPostedPurchaseInput input, string reason, int expectedRevision, CancellationToken ct = default) => throw new NotSupportedException();
    Task<IReadOnlyList<Alabed.Application.Services.InvoiceRevisionSummary>> ListRevisionsAsync(Guid invoiceId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Alabed.Application.Services.InvoiceRevisionSummary>>([]);
    Task<Alabed.Application.Services.InvoiceRevisionDiff> GetRevisionDiffAsync(Guid invoiceId, int revisionNo, CancellationToken ct = default) => throw new NotSupportedException();
}

/// <summary>One stored line of a posted purchase invoice. Discount/description/batch ride along unchanged (the screen does not edit them). DiscountRaw is hundredths for a percentage, piastres for an amount.</summary>
public sealed record PostedPurchaseLineData(Guid LineId, Guid ProductId, Guid ProductUnitId, string ProductName, string UnitName, Quantity Quantity, Money Cost,
    DiscountKind DiscountKind, long DiscountRaw, string? Description, string? BatchNo, DateOnly? ExpiryDate);

/// <summary>A posted purchase invoice opened for editing. Header discount and due date ride along unchanged.</summary>
public sealed record PostedPurchaseForEditData(Guid Id, string Number, int Revision, Alabed.Application.Services.EditEligibility Eligibility, DateOnly Date, TimeOnly? Time,
    Guid SupplierId, string SupplierName, string SupplierInvoiceNumber, string Notes, Money Shipping, DateOnly? DueDate, Guid? WarehouseId,
    DiscountKind HeaderDiscountKind, long HeaderDiscountRaw, IReadOnlyList<PostedPurchaseLineData> Lines, Money Paid);

public sealed record PurchaseDraftBrief(Guid Id, DateOnly Date, DateTime CreatedAt, string SupplierName, int LineCount, Money Total);
public sealed record PurchaseDraftDetail(Guid Id, DateOnly Date, Guid SupplierId, string SupplierName, string SupplierInvoiceNumber, string Notes, Money Shipping, IReadOnlyList<DraftLineData> Lines, TimeOnly? Time = null, Guid? WarehouseId = null);

public sealed partial class PurchaseLineViewModel : ObservableObject
{
    public PurchaseLineViewModel(ProductHit hit) { Hit = hit; }
    public ProductHit Hit { get; }
    /// <summary>Set for a line that is already stored on a posted invoice (the backend keeps it by this id). Null for a new line.</summary>
    public Guid? LineId { get; init; }
    /// <summary>Stored line fields the screen does not edit; sent back unchanged.</summary>
    public PostedPurchaseLineData? Stored { get; init; }
    [ObservableProperty] private int index;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Quantity), nameof(Total), nameof(TotalText))] private string quantityText = "1";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Cost), nameof(Total), nameof(TotalText))] private string costText = "";
    public string Name => Hit.Name;
    public string Unit => Hit.UnitName;
    public Quantity Quantity => ScaledNumber.TryParse(QuantityText, 3, out var q) ? Quantity.FromThousandths(q) : Quantity.Zero;
    public Money Cost => LineEntry.ParsePricePiastres(CostText) is { } p ? Money.FromPiastres(p) : Money.Zero;
    public Money Total => Cost.Times(Quantity);
    public string TotalText => Fmt.Money(Total);
}

/// <summary>PUR-01/02: purchase invoice. Supplier required, supplier's paper invoice number, items with cost, optional shipping, optional payment now. Stock is received when tracking is on.</summary>
/// <summary>E (purchases): one previous posted purchase invoice of the picked supplier (raw data, newest first).</summary>
public sealed record SupplierBriefRow(Guid InvoiceId, string? Number, DateOnly Date, TimeOnly? Time, int ItemCount, Money Total);

/// <summary>E (purchases): one brief row ready for display; a click opens the invoice's print preview.</summary>
public sealed record SupplierBriefItem(Guid InvoiceId, string Text);

public sealed partial class PurchaseInvoiceViewModel(IPurchaseInvoiceGateway gateway, IProductSearch search, IPartiesGateway parties, Func<DateTime>? clock = null) : ObservableObject, IShortcutTarget
{
    /// <summary>Set by the host: opens the purchase invoice history screen.</summary>
    public Action? OpenHistory { get; set; }
    [RelayCommand]
    private void GoToHistory() => OpenHistory?.Invoke();
    public Alabed.Presentation.Core.Common.WarehouseSelection Warehouse { get; } = new();
    private readonly Func<DateTime> now = clock ?? (() => DateTime.Now);
    public ObservableCollection<PurchaseLineViewModel> Lines { get; } = new();
    public ObservableCollection<ProductHit> Results { get; } = new();
    public ObservableCollection<PartyRow> SupplierResults { get; } = new();
    public ObservableCollection<PaymentMethodOption> PaymentMethods { get; } = new();

    [ObservableProperty] private string dateText = "";
    /// <summary>12-hour time of the invoice ("2:30 م"), default = now, picked from the time field.</summary>
    [ObservableProperty] private string timeText = "";
    private TimeOnly? PickedTime => Alabed.Presentation.Core.Common.AppFormat.TryParseTime(TimeText, out var t) ? t : null;
    [ObservableProperty] private Guid? supplierId;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SupplierLabel))] private string supplierName = "";
    [ObservableProperty] private string supplierInvoiceNumber = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Total), nameof(TotalText))] private string shippingText = "";
    [ObservableProperty] private string notes = "";
    [ObservableProperty] private string paidText = "";
    [ObservableProperty] private PaymentMethodOption? selectedMethod;
    [ObservableProperty] private string searchText = "";
    [ObservableProperty] private bool isPickingSupplier;
    [ObservableProperty] private string supplierSearch = "";
    [ObservableProperty] private int supplierHighlight = -1;
    /// <summary>Enter on a supplier name that does not exist asks "مورد مش موجود، تحب تضيفه؟" (نعم adds him inline).</summary>
    [ObservableProperty] private bool isConfirmingNewSupplier;
    [ObservableProperty] private string? postedNumber;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowStatusCard))] private string message = "";
    [ObservableProperty] private bool isError;

    public string SupplierLabel => SupplierId is null ? "لسه ماختارتش مورد" : SupplierName;
    public bool HasPostedNumber => PostedNumber is not null;
    /// <summary>A posted invoice is read-only unless it is open in edit mode.</summary>
    public bool PostedLocked => PostedNumber is not null && !IsEditingPosted;
    partial void OnPostedNumberChanged(string? value) => OnPropertyChanged(nameof(HasPostedNumber));
    partial void OnSupplierIdChanged(Guid? value) { OnPropertyChanged(nameof(SupplierLabel)); _ = RefreshSupplierBalanceAsync(); }
    partial void OnSupplierSearchChanged(string value)
    {
        if (SupplierId is not null && value == SupplierName) return;   // the picked name itself, not a new search
        SupplierId = null; IsConfirmingNewSupplier = false;
        if (string.IsNullOrWhiteSpace(value)) { IsPickingSupplier = false; return; }
        SupplierSearchTask = SearchSuppliersAsync();
    }

    /// <summary>The running suggestion search; tests await it after typing.</summary>
    public Task SupplierSearchTask { get; private set; } = Task.CompletedTask;
    partial void OnSearchTextChanged(string value) { _ = SearchProductsAsync(); }

    public Money Subtotal => Money.FromPiastres(Lines.Sum(l => l.Total.Piastres));
    public Money Shipping => LineEntry.ParsePricePiastres(ShippingText) is { } p ? Money.FromPiastres(p) : Money.Zero;
    public Money Total => Subtotal + Shipping;
    public string SubtotalText => Fmt.Money(Subtotal);
    public string TotalText => Fmt.Money(Total);
    private void Recalc() { OnPropertyChanged(nameof(Subtotal)); OnPropertyChanged(nameof(SubtotalText)); OnPropertyChanged(nameof(Total)); OnPropertyChanged(nameof(TotalText)); }

    private void Report(bool error, string text) { IsError = error; Message = text; }

    [RelayCommand]
    public async Task LoadAsync()
    {
        if (string.IsNullOrEmpty(DateText)) DateText = DateOnly.FromDateTime(now()).ToString(Alabed.Presentation.Core.Common.AppFormat.DatePattern, CultureInfo.InvariantCulture);
        await Warehouse.LoadAsync();
        if (string.IsNullOrEmpty(TimeText)) TimeText = Alabed.Presentation.Core.Common.AppFormat.Time(TimeOnly.FromDateTime(now()));
        PaymentMethods.Clear(); foreach (var m in await gateway.PaymentMethodsAsync()) PaymentMethods.Add(m);
        // Only a single cash method is preselected. With none or several the user picks; never the first in the list (it may be a bank transfer).
        if (SelectedMethod is null) { var cash = PaymentMethods.Where(m => m.IsCash).ToList(); SelectedMethod = cash.Count == 1 ? cash[0] : null; }
        ApplyRestoredPaymentMethod();   // a restored autosave pick waits for this list
    }

    public bool HandleAction(string actionId)
    {
        switch (actionId)
        {
            case "save-post": _ = SaveAndPostAsync(); return true;
            case "new-purchase": if (PostedNumber is not null) NewInvoice(); return true;
            case "void-document": OpenVoidDialog(); return true;
            case "pick-supplier": _ = OpenSupplierPickerAsync(); return true;
            case "cancel":
                if (VoidDialog is not null) { VoidDialog = null; return true; }
                if (IsConfirmingOpenDraft) { CancelOpenDraftCommand.Execute(null); return true; }
                if (IsConfirmingDeleteDraft) { IsConfirmingDeleteDraft = false; return true; }
                if (IsDraftListOpen) { IsDraftListOpen = false; return true; }
                if (IsConfirmingNewSupplier) { IsConfirmingNewSupplier = false; return true; }
                if (IsPickingSupplier) { IsPickingSupplier = false; return true; }
                return false;
            default: return false;
        }
    }

    // ---- supplier ----
    [RelayCommand]
    public async Task OpenSupplierPickerAsync()
    {
        if (PostedNumber is not null) return;
        var list = await parties.SuggestAsync("", true);
        SupplierResults.Clear(); foreach (var r in list) SupplierResults.Add(r);
        IsPickingSupplier = SupplierResults.Count > 0;
        SupplierHighlight = SupplierResults.Count > 0 ? 0 : -1;
    }

    private async Task SearchSuppliersAsync()
    {
        var list = await parties.SuggestAsync(SupplierSearch, true);
        SupplierResults.Clear(); foreach (var r in list) SupplierResults.Add(r);
        IsPickingSupplier = SupplierResults.Count > 0;
        SupplierHighlight = SupplierResults.Count > 0 ? 0 : -1;
    }

    [RelayCommand]
    private void PickSupplier(PartyRow? row)
    {
        if (row is null) return;
        IsPickingSupplier = false;
        SupplierId = row.Id; SupplierName = row.Name;
        SupplierSearch = row.Name;
        Report(false, "");
        _ = RefreshSupplierBriefAsync();   // E: his latest purchase invoices beside the name
    }

    /// <summary>F11 void dialog (PO-20/21): a written reason is mandatory.</summary>
    [ObservableProperty] private Alabed.Presentation.Core.Sales.VoidDialogViewModel? voidDialog;
    private Guid? postedInvoiceId;

    /// <summary>Void the invoice posted from this screen (F11). Older invoices are voided from the history screen.</summary>
    [RelayCommand]
    public void OpenVoidDialog()
    {
        if (postedInvoiceId is not { } id || PostedNumber is null) { Report(true, "مفيش فاتورة مترحّلة هنا تتلغي. افتحها من السجل الأول."); return; }
        Alabed.Presentation.Core.Sales.VoidDialogViewModel? d = null;
        d = new Alabed.Presentation.Core.Sales.VoidDialogViewModel(PostedNumber, async reason =>
        {
            try { await gateway.VoidAsync(id, reason); }
            catch (DomainException ex) when (ex.Message.Contains("Cannot void an invoice with payments", StringComparison.Ordinal))
            {
                d!.CanVoidWithPayments = true;
                throw new DomainException("الفاتورة دي عليها سداد مسجّل. لو عايز تلغيها والسداد المرتبط بيها يتلغي معاها، علّم على الخيار اللي تحت وأكّد تاني.");
            }
            Report(false, $"اتلغت فاتورة الشراء رقم {PostedNumber}. الأصل فاضل ظاهر والحركات اتعكست.");
            postedInvoiceId = null;
        })
        { ConfirmWithPayments = async reason =>
        {
            await gateway.VoidInvoiceWithPaymentsAsync(id, reason);
            Report(false, $"اتلغت فاتورة الشراء رقم {PostedNumber} والسداد المرتبط بيها.");
            postedInvoiceId = null;
        } };
        d.Closed += () => VoidDialog = null;
        VoidDialog = d;
    }

    /// <summary>The host's printing (preview from the supplier brief). Optional: no printer on non-Windows hosts.</summary>
    public Alabed.Presentation.Core.Sales.IInvoicePrinter? Printer { get; set; }
    /// <summary>E (purchases): brief of the picked supplier's previous purchase invoices; a click opens the invoice.</summary>
    public ObservableCollection<SupplierBriefItem> SupplierBriefItems { get; } = new();
    [ObservableProperty] private bool isShowingSupplierBrief;

    public async Task RefreshSupplierBriefAsync(CancellationToken ct = default)
    {
        var supplierId = SupplierId;
        if (supplierId is null) { SupplierBriefItems.Clear(); IsShowingSupplierBrief = false; return; }
        var rows = await gateway.SupplierBriefAsync(supplierId.Value, ct);
        if (SupplierId != supplierId) return;   // the picker moved on while we loaded
        SupplierBriefItems.Clear();
        foreach (var r in rows)
        {
            var number = r.Number is { } n ? $"فاتورة {n}" : "فاتورة بدون رقم";
            var when = r.Time is { } t ? $"{Alabed.Presentation.Core.Common.AppFormat.Date(r.Date)} {Alabed.Presentation.Core.Common.AppFormat.Time(t)}" : Alabed.Presentation.Core.Common.AppFormat.Date(r.Date);
            var items = r.ItemCount == 1 ? "صنف واحد" : r.ItemCount == 2 ? "صنفين" : r.ItemCount <= 10 ? $"{r.ItemCount} أصناف" : $"{r.ItemCount} صنف";
            SupplierBriefItems.Add(new SupplierBriefItem(r.InvoiceId, $"{number} — {when} — {items} — {Alabed.Presentation.Core.Sales.Fmt.Money(r.Total)}"));
        }
        IsShowingSupplierBrief = SupplierBriefItems.Count > 0;
        if (IsBriefOpen) BriefHighlight = SupplierBriefItems.Count > 0 ? 0 : -1;
    }

    // ---- party-history dropdown (39725774/39728506): a button beside the supplier opens a floating list; Up/Down moves, Enter opens the highlighted invoice. No fixed panel, no multi-select.
    [ObservableProperty] private bool isBriefOpen;
    [ObservableProperty] private int briefHighlight = -1;

    [RelayCommand]
    private void ToggleBrief()
    {
        IsBriefOpen = !IsBriefOpen;
        if (!IsBriefOpen) return;
        BriefHighlight = SupplierBriefItems.Count > 0 ? 0 : -1;
        if (SupplierId is null) Report(false, "اختار مورد الأول عشان تشوف فواتيره ورصيده.");
        else if (SupplierBriefItems.Count == 0) Report(false, "مفيش فواتير سابقة للمورد ده.");
    }

    /// <summary>Up/Down inside the brief dropdown.</summary>
    public void MoveBriefHighlight(int delta)
    {
        if (SupplierBriefItems.Count == 0) return;
        BriefHighlight = Math.Clamp(BriefHighlight + delta, 0, SupplierBriefItems.Count - 1);
    }

    /// <summary>Enter inside the brief dropdown: open the highlighted invoice in the read-only preview.</summary>
    public async Task OpenHighlightedBriefAsync()
    {
        if (BriefHighlight < 0 || BriefHighlight >= SupplierBriefItems.Count) return;
        await OpenBriefInvoiceAsync(SupplierBriefItems[BriefHighlight]);
    }

    // ---- supplier balance (what we owe him / what he owes us), shown inside the brief dropdown ----
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasBalance))] private string balanceText = "";
    public bool HasBalance => BalanceText.Length > 0;
    private int balanceVersion;

    public async Task RefreshSupplierBalanceAsync(CancellationToken ct = default)
    {
        var v = ++balanceVersion;
        if (SupplierId is not { } id) { BalanceText = ""; return; }
        try
        {
            var b = await gateway.GetSupplierBalanceAsync(id, ct);
            if (v != balanceVersion) return;
            // clear debtor/creditor labels (39725774): مدين = he owes us, دائن = we owe him, with the plain-words helper in brackets
            BalanceText = b is not { } m ? ""
                : m.Piastres > 0 ? $"مدين: {Alabed.Presentation.Core.Sales.Fmt.Money(m)} ج (عليه)"
                : m.Piastres < 0 ? $"دائن: {Alabed.Presentation.Core.Sales.Fmt.Money(Money.FromPiastres(-m.Piastres))} ج (ليه علينا)"
                : "متصفر";
        }
        catch (Exception) { if (v == balanceVersion) BalanceText = ""; }
    }

    /// <summary>E (purchases): a click on a brief row opens that invoice in the print preview.</summary>
    [RelayCommand]
    private async Task OpenBriefInvoiceAsync(SupplierBriefItem? row)
    {
        IsBriefOpen = false;
        if (row is null || Printer is null) return;
        var model = await gateway.BuildPostedPrintModelAsync(row.InvoiceId);
        if (model is null) { Report(true, "الفاتورة دي مش متاحة دلوقتي."); return; }
        Printer.Preview(model);
    }

    /// <summary>Up/Down in the suggestion list.</summary>
    public void MoveSupplierHighlight(int delta)
    {
        if (SupplierResults.Count == 0) return;
        SupplierHighlight = Math.Clamp(SupplierHighlight + delta, 0, SupplierResults.Count - 1);
    }

    /// <summary>Enter in the supplier box: pick the highlighted (or exact) suggestion; an unknown name asks to add him.</summary>
    public async Task CommitSupplierSearchAsync()
    {
        if (PostedNumber is not null) return;
        if (IsConfirmingNewSupplier) { await ConfirmNewSupplierAsync(); return; }   // Enter = نعم while the confirm is open
        if (SupplierId is not null && SupplierSearch.Trim() == SupplierName) { IsPickingSupplier = false; return; }
        if (SupplierHighlight >= 0 && SupplierHighlight < SupplierResults.Count) { PickSupplier(SupplierResults[SupplierHighlight]); return; }
        var exact = SupplierResults.FirstOrDefault(r => r.Name.Trim() == SupplierSearch.Trim());
        if (exact is not null) { PickSupplier(exact); return; }
        if (string.IsNullOrWhiteSpace(SupplierSearch)) return;
        IsPickingSupplier = false; IsConfirmingNewSupplier = true;
    }

    [RelayCommand]
    private async Task ConfirmNewSupplierAsync()
    {
        var name = SupplierSearch.Trim();
        if (name.Length == 0) { IsConfirmingNewSupplier = false; return; }
        try
        {
            var row = await parties.AddAsync(name, PartyType.Supplier, null, null, default);
            IsConfirmingNewSupplier = false;
            PickSupplier(row);
            Report(false, $"اتسجّل المورد: {row.Name}.");
        }
        catch (Exception ex) { Report(true, "المورد مقدرتش يتسجّل" + Returns.ReturnsText.Detail(ex.Message)); }
    }

    [RelayCommand] private void CancelNewSupplier() => IsConfirmingNewSupplier = false;

    [RelayCommand] private void CloseSupplierPicker() => IsPickingSupplier = false;

    // ---- items ----
    private async Task SearchProductsAsync()
    {
        Results.Clear();
        if (string.IsNullOrWhiteSpace(SearchText)) return;
        foreach (var h in await search.SearchAsync(SearchText.Trim(), 8)) Results.Add(h);
    }

    /// <summary>▾ beside the product box: open the full product list.</summary>
    [RelayCommand]
    private async Task ListAllProductsAsync()
    {
        var hits = await search.ListAllAsync(100);
        Results.Clear(); foreach (var h in hits) Results.Add(h);
    }

    [RelayCommand]
    public async Task SubmitSearchAsync()
    {
        if (Results.Count == 0 && !string.IsNullOrWhiteSpace(SearchText))
        {
            var byCode = await search.FindByBarcodeAsync(SearchText.Trim());
            if (byCode is not null) { AddProduct(byCode); return; }
            Report(true, "مفيش صنف بالاسم ده. ضيفه من شاشة الأصناف الأول."); return;
        }
        if (Results.Count > 0) BeginAdd(Results[0]);
    }

    [RelayCommand] private void PickResult(ProductHit? hit) { if (hit is not null) BeginAdd(hit); }

    // --- C: the add row. A picked product is staged here with الكمية and السعر in the same row; Enter adds the line.
    private ProductHit? pendingAdd;
    /// <summary>Display of the staged product (name + unit).</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPendingAdd))] private string pendingProductText = "";
    [ObservableProperty] private string addQtyText = "1";
    [ObservableProperty] private string addPriceText = "";
    [ObservableProperty] private string addLineTotalText = "";
    public bool HasPendingAdd => pendingAdd is not null;

    private void BeginAdd(ProductHit hit)
    {
        if (PostedLocked) { Report(true, "الفاتورة اترحّلت. ابدأ فاتورة جديدة."); return; }
        SearchText = ""; Results.Clear();
        pendingAdd = hit;
        PendingProductText = $"{hit.Name} ({hit.UnitName})";
        AddQtyText = "1";
        AddPriceText = hit.DefaultCost is { } dc && dc.IsPositive ? ScaledNumber.FormatPlain(dc.Piastres, 2, true) : "";
        UpdateAddTotal();
    }

    partial void OnAddQtyTextChanged(string value) => UpdateAddTotal();
    partial void OnAddPriceTextChanged(string value) => UpdateAddTotal();

    private void UpdateAddTotal()
    {
        if (pendingAdd is null) { AddLineTotalText = ""; return; }
        var q = LineEntry.Parse(AddQtyText, [pendingAdd.UnitName]);
        var p = LineEntry.ParsePricePiastres(AddPriceText);
        AddLineTotalText = q is not null && p is not null
            ? Alabed.Presentation.Core.Sales.Fmt.Money(Money.FromPiastres(p.Value).Times(Quantity.FromThousandths(q.QuantityThousandths)))
            : "";
    }

    /// <summary>Enter on السعر (or the أضف button): add the staged line with the typed quantity and cost, then back to the product box.</summary>
    [RelayCommand]
    private void CommitPendingAdd()
    {
        if (pendingAdd is not { } hit) return;
        if (PostedLocked) { Report(true, "الفاتورة اترحّلت. ابدأ فاتورة جديدة."); return; }
        var q = LineEntry.Parse(AddQtyText, [hit.UnitName]);
        if (q is null) { Report(true, "مش فاهم الكمية المكتوبة. اكتب رقم زي 3."); return; }
        var priceText = AddPriceText.Trim();
        if (priceText.Length > 0 && LineEntry.ParsePricePiastres(priceText) is null) { Report(true, "السعر مش مفهوم. اكتب رقم زي 68.50."); return; }
        var existing = Lines.FirstOrDefault(l => l.Hit.ProductUnitId == hit.ProductUnitId);
        if (existing is not null)
        {
            existing.QuantityText = ScaledNumber.FormatPlain(existing.Quantity.Thousandths + q.QuantityThousandths, 3, true);
            if (priceText.Length > 0) existing.CostText = priceText;
        }
        else
        {
            var line = new PurchaseLineViewModel(hit) { QuantityText = ScaledNumber.FormatPlain(q.QuantityThousandths, 3, true) };
            if (priceText.Length > 0) line.CostText = priceText;
            else if (hit.DefaultCost is { } dc && dc.IsPositive) line.CostText = ScaledNumber.FormatPlain(dc.Piastres, 2, true);
            line.PropertyChanged += (_, _) => Recalc();
            Lines.Add(line);
            for (var i = 0; i < Lines.Count; i++) Lines[i].Index = i + 1;
        }
        ClearPendingAdd(); Recalc(); Report(false, "");
    }

    /// <summary>Escape on the add row: drop the staged product.</summary>
    [RelayCommand]
    private void CancelPendingAdd() => ClearPendingAdd();

    private void ClearPendingAdd()
    {
        pendingAdd = null;
        PendingProductText = ""; AddQtyText = "1"; AddPriceText = ""; AddLineTotalText = "";
    }

    public void AddProduct(ProductHit hit)
    {
        if (PostedLocked) { Report(true, "الفاتورة اترحّلت. ابدأ فاتورة جديدة."); return; }
        var existing = Lines.FirstOrDefault(l => l.Hit.ProductUnitId == hit.ProductUnitId);
        if (existing is not null)
        {
            var q = existing.Quantity + Quantity.FromThousandths(1000);
            existing.QuantityText = ScaledNumber.FormatPlain(q.Thousandths, 3, true);
        }
        else
        {
            var line = new PurchaseLineViewModel(hit);
            if (hit.DefaultCost is { } dc && dc.IsPositive) line.CostText = ScaledNumber.FormatPlain(dc.Piastres, 2, true);   // optional item cost; still required to post
            line.PropertyChanged += (_, _) => Recalc();
            Lines.Add(line);
            for (var i = 0; i < Lines.Count; i++) Lines[i].Index = i + 1;
        }
        SearchText = ""; Results.Clear(); Recalc(); Report(false, "");
    }

    [RelayCommand]
    private void RemoveLine(PurchaseLineViewModel? line)
    {
        if (line is null || PostedLocked) return;
        if (line.LineId is not null) { Report(true, "مينفعش تشيل سطر مترحّل. تقدر تزوّد الكمية أو تضيف أصناف بس."); return; }
        Lines.Remove(line);
        for (var i = 0; i < Lines.Count; i++) Lines[i].Index = i + 1;
        Recalc();
    }

    // ---- save + post ----
    public IReadOnlyList<string> Validate()
    {
        var p = new List<string>();
        if (SupplierId is null) p.Add("اختار المورد الأول.");
        if (!Alabed.Grid.InputText.TryParseDate(DateText?.Trim(), out _))
            p.Add("التاريخ لازم يكون بالشكل يوم/شهر/سنة، مثلا 27/11/2026.");
        if (Lines.Count == 0) { p.Add("الفاتورة فاضية. أضف صنف واحد على الأقل."); return p; }
        var badQty = Lines.Where(l => !l.Quantity.IsPositive).Select(l => l.Index).ToList();
        var noCost = Lines.Where(l => !l.Cost.IsPositive).Select(l => l.Index).ToList();
        if (badQty.Count > 0) p.Add($"الكمية صفر أو مش مفهومة في السطر {string.Join("، ", badQty)}.");
        if (noCost.Count > 0) p.Add($"اكتب سعر الشراء في السطر {string.Join("، ", noCost)}.");
        if (!string.IsNullOrWhiteSpace(ShippingText) && LineEntry.ParsePricePiastres(ShippingText) is null) p.Add("مصاريف الشحن لازم تكون رقم.");
        if (!string.IsNullOrWhiteSpace(PaidText))
        {
            if (LineEntry.ParsePricePiastres(PaidText) is not { } paid) p.Add("المبلغ المدفوع لازم يكون رقم.");
            else if (paid > Total.Piastres) p.Add("المدفوع أكبر من إجمالي الفاتورة.");
            else if (paid > 0 && SelectedMethod is null) p.Add("اختار الخزينة اللي دفعت منها.");
        }
        return p;
    }

    public CreatePurchaseInvoiceInput BuildInput()
    {
        Alabed.Grid.InputText.TryParseDate(DateText.Trim(), out var date);
        return new CreatePurchaseInvoiceInput(date, SupplierId!.Value, string.IsNullOrWhiteSpace(SupplierInvoiceNumber) ? null : SupplierInvoiceNumber.Trim(), Warehouse.Id, null,
            string.IsNullOrWhiteSpace(Notes) ? null : Notes.Trim(),
            Lines.Select(l => new InvoiceLineInput(l.Hit.ProductId, l.Hit.ProductUnitId, l.Quantity.ToUnits(), l.Cost.ToPounds())).ToList(),
            Shipping.ToPounds(), Time: PickedTime);
    }

    [RelayCommand]
    public async Task SaveAndPostAsync()
    {
        if (IsEditingPosted) { OpenEditReason(); return; }
        if (PostedNumber is not null) { Report(true, "الفاتورة دي اترحّلت. ابدأ فاتورة جديدة."); return; }
        var problems = Validate();
        if (problems.Count > 0) { Report(true, string.Join(" ", problems)); return; }
        var paid = LineEntry.ParsePricePiastres(PaidText) ?? 0;
        try
        {
            autosave?.Invalidate(); if (autosave is not null) await autosave.WaitIdleAsync();   // a pending autosave never resurrects or interleaves with the post
            var r = currentDraftId is { } did
                ? await gateway.PostDraftAsync(did, BuildInput(), paid / 100m, paid > 0 ? SelectedMethod?.Id : null)
                : await gateway.PostAsync(BuildInput(), paid / 100m, paid > 0 ? SelectedMethod?.Id : null);
            PostedNumber = r.Number; postedInvoiceId = r.InvoiceId; Warehouse.IsLocked = true; currentDraftId = null; savedSignature = null; OnPropertyChanged(nameof(IsDraft)); OnPropertyChanged(nameof(DraftBanner)); await RefreshDraftsAsync();
            InvalidateAutosave(true);   // posted work has nothing left to recover
            Report(r.PaymentProblem is not null, r.PaymentProblem is null
                ? $"اترحّلت فاتورة الشراء رقم {r.Number}." + (paid > 0 ? $" واتسجّل دفع {Fmt.Money(Money.FromPiastres(paid))} ج للمورد." : " المتبقي على المورد: " + TotalText + " ج.")
                : $"اترحّلت فاتورة الشراء رقم {r.Number} لكن الدفع للمورد ما اتسجّلش: {r.PaymentProblem} سجّله من الخزينة.");
        }
        catch (DomainException ex) { Report(true, ReturnsText.Arabic(ex.Message)); }
        catch (Exception) { Report(true, "الفاتورة ماترحّلتش. اتأكد من المورد والأصناف وجرّب تاني."); }
    }

    [RelayCommand]
    public void NewInvoice()
    {
        Warehouse.NewDocument();
        InvalidateAutosave(true);   // starting over drops the recovery snapshot; an in-flight save aborts
        currentDraftId = null; savedSignature = null; OnPropertyChanged(nameof(IsDraft)); OnPropertyChanged(nameof(DraftBanner));
        Lines.Clear(); Results.Clear(); SupplierId = null; SupplierName = ""; SupplierInvoiceNumber = ""; ShippingText = ""; Notes = ""; PaidText = "";
        PostedNumber = null; postedInvoiceId = null; VoidDialog = null; SearchText = ""; IsPickingSupplier = false; SupplierBriefItems.Clear(); IsShowingSupplierBrief = false; IsBriefOpen = false; BalanceText = "";
        DateText = DateOnly.FromDateTime(now()).ToString(Alabed.Presentation.Core.Common.AppFormat.DatePattern, CultureInfo.InvariantCulture);
        TimeText = Alabed.Presentation.Core.Common.AppFormat.Time(TimeOnly.FromDateTime(now()));
        Recalc(); Report(false, "");
    }

    /// <summary>True while items are typed in and not posted (the shell can warn before leaving).</summary>
    public bool HasUnfinishedInvoice => PostedNumber is null && Lines.Count > 0;
}
