using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Alabed.Application;
using Alabed.Domain.Common;
using Alabed.Domain.Services;
using Alabed.Grid;
using Alabed.Printing;

namespace Alabed.Presentation.Core.Sales;

public enum SoundKind { Success, Error }

/// <summary>The host's printing: preview with the paper picker (F10), or straight to the default printer (F12 / silent print on post, SAL-21).</summary>
public interface IInvoicePrinter
{
    void Preview(InvoicePrintModel model);
    void PrintSilent(InvoicePrintModel model);
}

/// <summary>One saved draft in the drafts list (no invoice number yet: numbers are given at posting).</summary>
public sealed record DraftBrief(Guid Id, DateOnly Date, DateTime CreatedAt, string CustomerName, int LineCount, Money Total);

/// <summary>E: one previous posted invoice of the picked customer (raw data from the backend, newest first).</summary>
public sealed record CustomerBriefRow(Guid InvoiceId, string? Number, DateOnly Date, TimeOnly? Time, int ItemCount, Money Total);

/// <summary>E: one brief row ready for display; a click opens the invoice's print preview.</summary>
public sealed record CustomerBriefItem(Guid InvoiceId, string Text);
public sealed record DraftLineData(Guid ProductId, Guid ProductUnitId, string ProductName, Quantity Quantity, Money Price, long DiscountPercentHundredths);
public sealed record DraftDetail(Guid Id, DateOnly Date, Guid? CustomerId, string CustomerName, long InvoiceDiscountPercentHundredths, IReadOnlyList<DraftLineData> Lines, long InvoiceDiscountAmountPiastres = 0, TimeOnly? Time = null, Guid? WarehouseId = null);

public interface ISalesInvoiceGateway
{
    /// <summary>What the customer owes us right now (negative = we owe him). Null when unavailable.</summary>
    Task<Money?> GetCustomerBalanceAsync(Guid customerId, CancellationToken ct = default) => Task.FromResult<Money?>(null);
    /// <summary>E: the customer's latest posted invoices, newest first.</summary>
    Task<IReadOnlyList<CustomerBriefRow>> CustomerBriefAsync(Guid customerId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<CustomerBriefRow>>([]);
    /// <summary>E: a print model of an old posted invoice, previewed from the brief. Null when the invoice is gone.</summary>
    Task<InvoicePrintModel?> BuildPostedPrintModelAsync(Guid invoiceId, CancellationToken ct = default) => Task.FromResult<InvoicePrintModel?>(null);
    /// <summary>No-negative-stock rule: can this quantity (in the picked unit, times conversionFactor) be sold from the main warehouse? Ok=false carries the backend's Arabic refusal. OnHand is in base units.</summary>
    Task<(bool Ok, decimal OnHand, string? Message)> CheckCanSellAsync(Guid productId, decimal quantity = 0m, decimal conversionFactor = 1m, CancellationToken ct = default) => Task.FromResult((true, 0m, (string?)null));
    Task<(bool Ok, decimal OnHand, string? Message)> CheckWarehouseAsync(Guid? warehouseId, Guid productId, decimal quantity = 0m, decimal conversionFactor = 1m, CancellationToken ct = default) => CheckCanSellAsync(productId, quantity, conversionFactor, ct);
    Task<IReadOnlyList<DraftBrief>> ListDraftsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<DraftBrief>>([]);
    Task<DraftDetail> GetDraftAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
    Task<Guid> UpdateDraftAsync(Guid id, CreateSalesInvoiceInput input, CancellationToken ct = default) => throw new NotSupportedException();
    Task DeleteDraftAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
    Task<PriceSuggestion?> SuggestPriceAsync(Guid productUnitId, Guid? customerId, CancellationToken ct = default);
    Task<Guid> SaveDraftAsync(CreateSalesInvoiceInput input, CancellationToken ct = default);
    Task<PostResult> PostAsync(Guid invoiceId, PostSalesOptions options, CancellationToken ct = default);
    /// <summary>Active payment methods for the cash picker. IsCash marks the one the picker preselects. Empty when the host offers none.</summary>
    Task<IReadOnlyList<Returns.PaymentMethodOption>> PaymentMethodsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Returns.PaymentMethodOption>>([]);
    Task VoidAsync(Guid invoiceId, string reason, CancellationToken ct = default) => throw new NotSupportedException();
    /// <summary>10.3: the batch a sale line should default to (oldest expiry with stock in that warehouse), or null when the product has no batch with a balance there.</summary>
    Task<BatchPick?> SuggestBatchAsync(Guid productId, Guid warehouseId, CancellationToken ct = default) => Task.FromResult<BatchPick?>(null);
    /// <summary>Stage 9 (D1): whether money is allocated to this invoice, so the void dialog can say what happens to it.</summary>
    Task<bool> HasPaymentsAsync(Guid invoiceId, CancellationToken ct = default) => Task.FromResult(false);
    /// <summary>Customer balance just before and right after a posted invoice, for the print footer. Null for the cash customer or when unavailable.</summary>
    Task<(Money Previous, Money After)?> GetBalanceNoteAsync(Guid invoiceId, CancellationToken ct = default) => Task.FromResult<(Money, Money)?>(null);
    /// <summary>PAY-05: the customer's unused credit (payments not tied to an invoice) and what is still open on this invoice. Null when there is nothing to offset.</summary>
    Task<(Money Credit, Money Outstanding)?> GetCreditOfferAsync(Guid invoiceId, CancellationToken ct = default) => Task.FromResult<(Money, Money)?>(null);
    /// <summary>Offsets the invoice from the customer's credit, oldest payment first. No cash moves. Returns the amount applied.</summary>
    Task<Money> ApplyCreditAsync(Guid invoiceId, CancellationToken ct = default) => throw new NotSupportedException();
    /// <summary>PAY-04: invoice total when a schedule can be set (named customer, not cash, not fully paid); otherwise null.</summary>
    Task<Money?> GetInstallmentBasisAsync(Guid invoiceId, CancellationToken ct = default) => Task.FromResult<Money?>(null);
    Task SetInstallmentsAsync(Guid invoiceId, IReadOnlyList<(DateOnly Due, Money Amount)> items, CancellationToken ct = default) => throw new NotSupportedException();
    // ---- posted-invoice edit with revisions (backend v18) ----
    /// <summary>Cheap early check for the edit button. Same refusals the backend gives at submit.</summary>
    Task<Alabed.Application.Services.EditEligibility> CanEditAsync(Guid invoiceId, CancellationToken ct = default) => throw new NotSupportedException();
    Task<PostedForEditData> LoadPostedForEditAsync(Guid invoiceId, CancellationToken ct = default) => throw new NotSupportedException();
    /// <summary>E3: last edit of a posted invoice ("معدّلة" on the print and in the lists). Null = never edited.</summary>
    Task<DateTime?> GetEditMarkAsync(Guid invoiceId, CancellationToken ct = default) => Task.FromResult<DateTime?>(null);
    Task<Alabed.Application.Services.PostedEditOutcome> EditPostedAsync(Guid invoiceId, EditPostedSalesInput input, string reason, int expectedRevision, CancellationToken ct = default) => throw new NotSupportedException();
    Task<IReadOnlyList<Alabed.Application.Services.InvoiceRevisionSummary>> ListRevisionsAsync(Guid invoiceId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Alabed.Application.Services.InvoiceRevisionSummary>>([]);
    Task<Alabed.Application.Services.InvoiceRevisionDiff> GetRevisionDiffAsync(Guid invoiceId, int revisionNo, CancellationToken ct = default) => throw new NotSupportedException();
}

/// <summary>A posted invoice opened for editing. LineIds is parallel to Detail.Lines (the backend keeps a line by its id). Header fields the screen does not show ride along unchanged.</summary>
public sealed record PostedForEditData(Guid Id, string Number, int Revision, Alabed.Application.Services.EditEligibility Eligibility,
    DraftDetail Detail, IReadOnlyList<Guid> LineIds, Guid? PriceListId, DateOnly? DueDate, string? Notes, bool HasAmountLineDiscount, Guid? CashCustomerId, Money Paid);

public static class Fmt
{
    /// <summary>Print footer: previous balance and balance after, "مدين" when the customer owes us, "دائن" when we owe them.</summary>
    public static string BalanceNote((Money Previous, Money After) b)
    {
        static string Side(Money m) => $"{ScaledNumber.Format(Math.Abs(m.Piastres), 2, false)} {(m.Piastres < 0 ? "دائن" : "مدين")}";
        return $"الرصيد السابق: {Side(b.Previous)}\nالرصيد بعد الفاتورة: {Side(b.After)}";
    }

    public static string Money(Money m) => (m.Piastres < 0 ? "\u200E" : "") + ScaledNumber.Format(m.Piastres, 2, false);   // LRM pins the minus to the left of the digits inside RTL text
    public static string Qty(Quantity q) => ScaledNumber.Format(q.Thousandths, 3, true);
    public static string Percent(long hundredths) => hundredths == 0 ? "" : ScaledNumber.Format(hundredths, 2, true);
}

public sealed partial class SalesLineViewModel : ObservableObject
{
    /// <summary>Set by the invoice: applies typed quantity text ("3", "3*100", "2علبة") to this line.</summary>
    internal Func<SalesLineViewModel, string, bool>? ApplyQuantity { get; set; }
    internal Action<string>? Report { get; set; }
    [ObservableProperty] private int index;
    /// <summary>Monotonic edit counter: a stock answer that arrives after a newer edit is stale and must not touch the line.</summary>
    internal long EditVersion;
    public string? Code => Hit.Code;

    public string QuantityText
    {
        get => Fmt.Qty(Quantity);
        set { if (ApplyQuantity?.Invoke(this, value) != true) OnPropertyChanged(); }
    }
    public string PriceText
    {
        get => Fmt.Money(Price);
        set
        {
            if (LineEntry.ParsePricePiastres(value) is { } p) Price = Money.FromPiastres(p);
            else { Report?.Invoke("السعر مش مفهوم. اكتب رقم زي 68.50."); OnPropertyChanged(); }
        }
    }
    public string DiscountText
    {
        get => Fmt.Percent(DiscountPercentHundredths);
        set
        {
            if (string.IsNullOrWhiteSpace(value)) { DiscountPercentHundredths = 0; return; }
            var t = Alabed.Grid.InputText.Number(value?.Replace("%", "").Replace("٪", ""));
            if (decimal.TryParse(t, System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var d) && d is >= 0 and <= 100)
                DiscountPercentHundredths = (long)Math.Round(d * 100m, 0, MidpointRounding.AwayFromZero);
            else { Report?.Invoke("الخصم لازم يكون نسبة من 0 إلى 100."); OnPropertyChanged(); }
        }
    }
    public string LineTotalText => Fmt.Money(LineTotal);

    public SalesLineViewModel(ProductHit hit, IReadOnlyList<ProductHit> units, Quantity qty, Money price)
    {
        Hit = hit; Units = units; quantity = qty; this.price = price;
    }

    public ProductHit Hit { get; private set; }
    /// <summary>10.3: a tracked item is sold from a named batch; the screen pre-picks the oldest expiry with stock.</summary>
    public bool TracksExpiry => Hit.TracksExpiry;
    public System.Collections.ObjectModel.ObservableCollection<Alabed.Presentation.Core.Transfers.BatchOption> Batches { get; } = [];
    [ObservableProperty] private Alabed.Presentation.Core.Transfers.BatchOption? selectedBatch;
    [ObservableProperty] private string availableText = "";
    /// <summary>The batch this line sells from. Null for an item that does not track expiry.</summary>
    public Guid? BatchId => SelectedBatch?.Id;

    partial void OnSelectedBatchChanged(Alabed.Presentation.Core.Transfers.BatchOption? value)
        => AvailableText = value is null ? "" : value.BalanceUnits.ToString("#,##0.###", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Fills the batch list and selects the FEFO pick (or the first batch that still has stock).</summary>
    public void SetBatches(IReadOnlyList<Alabed.Presentation.Core.Transfers.BatchOption> batches, Guid? pick)
    {
        Batches.Clear();
        foreach (var b in batches) Batches.Add(b);
        SelectedBatch = Batches.FirstOrDefault(b => b.Id == pick) ?? Batches.FirstOrDefault();
        if (Batches.Count == 0) AvailableText = "";
        OnPropertyChanged(nameof(TracksExpiry));
    }
    /// <summary>The stored line this row came from while a posted invoice is edited. Null for new rows.</summary>
    public Guid? LineId { get; set; }
    public IReadOnlyList<ProductHit> Units { get; }
    public string Name => Hit.Name;
    public string UnitName => Hit.UnitName;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Gross), nameof(DiscountAmount), nameof(LineTotal), nameof(LineTotalText), nameof(QuantityText))] private Quantity quantity;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Gross), nameof(DiscountAmount), nameof(LineTotal), nameof(LineTotalText), nameof(PriceText), nameof(SelectedPriceChoice))] private Money price;
    /// <summary>Line discount in hundredths of a percent (5.00% = 500).</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DiscountAmount), nameof(LineTotal), nameof(LineTotalText), nameof(DiscountText))] private long discountPercentHundredths;

    public Money Gross => Price.Times(Quantity);
    public Money DiscountAmount => InvoicePricing.ComputeDiscount(Gross,
        DiscountPercentHundredths > 0 ? DiscountKind.Percentage : DiscountKind.None, DiscountPercentHundredths);
    public Money LineTotal => Gross - DiscountAmount;

    public void SwitchUnit(ProductHit hit) { Hit = hit; OnPropertyChanged(nameof(UnitName)); OnPropertyChanged(nameof(Code)); OnPropertyChanged(nameof(PriceChoices)); OnPropertyChanged(nameof(HasPriceChoices)); OnPropertyChanged(nameof(SelectedPriceChoice)); OnPropertyChanged(nameof(TracksExpiry)); }

    /// <summary>Named prices of this item and unit (جملة / قطاعي...), with the normal price first. Empty when the item has no named price. Picking one only sets the line price; it stays editable.</summary>
    public IReadOnlyList<NamedPrice> PriceChoices => Hit.OtherPrices is { Count: > 0 } o
        ? (Hit.DefaultPrice is { } d ? [new NamedPrice("السعر العادي", d), .. o] : o) : [];
    public bool HasPriceChoices => PriceChoices.Count > 0;
    public NamedPrice? SelectedPriceChoice
    {
        get => PriceChoices.FirstOrDefault(c => c.Price == Price);
        set { if (value is not null) Price = value.Price; }
    }
}

/// <summary>
/// Sales invoice screen logic (Build 1). Money and quantity are Money/Quantity end to end; the totals use the
/// domain's InvoicePricing so the screen and the posted document cannot disagree.
/// </summary>
public sealed partial class SalesInvoiceViewModel : ObservableObject, IShortcutTarget
{
    private readonly IProductSearch search;
    private readonly Parties.IPartiesGateway? parties;
    private readonly ISalesInvoiceGateway gateway;
    public Alabed.Presentation.Core.Common.WarehouseSelection Warehouse { get; } = new();
    private readonly Func<DateTime> now;
    private string? lastScanCode; private DateTime lastScanAt; private SalesLineViewModel? lastScanLine;

    public SalesInvoiceViewModel(IProductSearch search, ISalesInvoiceGateway gateway, Func<DateTime>? now = null, IQuickAddGateway? quickAddGateway = null, Parties.IPartiesGateway? parties = null)
    {
        this.parties = parties;
        this.search = search; this.gateway = gateway; this.quickAddGateway = quickAddGateway; this.now = now ?? (() => DateTime.UtcNow);
        Date = DateOnly.FromDateTime(LocalNow()); TimeText = Alabed.Presentation.Core.Common.AppFormat.Time(TimeOnly.FromDateTime(LocalNow()));
        Lines.CollectionChanged += (_, e) =>
        {
            if (e.NewItems != null)
                foreach (SalesLineViewModel l in e.NewItems)
                { l.ApplyQuantity = ApplyQuantityText; l.Report = m => { Report(true, m); SoundRequested?.Invoke(SoundKind.Error); }; l.PropertyChanged += (_, _) => Recalc(); }
            for (var i = 0; i < Lines.Count; i++) Lines[i].Index = i + 1;
            Recalc();
        };
        Lines.CollectionChanged += (_, _) => AutosaveTouch();
    }

    private readonly IQuickAddGateway? quickAddGateway;
    public IInvoicePrinter? Printer { get; set; }
    /// <summary>Set by the host: opens the sales return screen for a posted invoice number.</summary>
    public Func<string, Task>? OpenReturn { get; set; }
    /// <summary>Set by the host: opens the sales invoice history screen.</summary>
    public Action? OpenHistory { get; set; }
    [RelayCommand]
    private void GoToHistory() => OpenHistory?.Invoke();
    [RelayCommand]
    private async Task OpenReturnAsync()
    {
        if (PostedNumber is not { } n) { Report(true, "رحّل الفاتورة الأول، وبعدين اعمل ليها مرتجع."); return; }
        if (OpenReturn is not null) await OpenReturn(n);
    }
    /// <summary>Shop name and details shown in the printed header. Set by the host from settings.</summary>
    public Alabed.Presentation.Core.Settings.PrintSettingsState? Settings { get; set; }
    private string ShopName => Settings?.Current.ShopName ?? "العابد لقطع الغيار";
    private string ShopDetails => Settings?.Current.Details ?? "";
    /// <summary>SAL-21: print straight to the default printer when an invoice is posted. Off until the owner turns it on.</summary>
    [ObservableProperty] private bool silentPrintOnPost;
    /// <summary>Snapshot of the last posted invoice, so F10/F12 print that invoice even after the screen moves on.</summary>
    private InvoicePrintModel? lastPrintModel;

    public InvoicePrintModel BuildPrintModel(string number, string? balanceNote = null)
    {
        var total = Total;
        var paid = Received is { } r ? (r < total ? r : total) : Money.Zero;
        var remaining = total - paid;
        var hasDiscount = Lines.Any(l => l.DiscountPercentHundredths > 0);
        var type = remaining.Piastres <= 0 ? "نقدي" : paid.Piastres > 0 ? "آجل جزئي" : "آجل";
        return new InvoicePrintModel(
            ShopName, ShopDetails, "فاتورة بيع", number, Date.ToString(Alabed.Presentation.Core.Common.AppFormat.DatePattern, System.Globalization.CultureInfo.InvariantCulture), CustomerName, type,
            Lines.Select(l => new PrintLine(l.Name, l.UnitName, l.QuantityText, l.PriceText,
                l.DiscountPercentHundredths > 0 ? l.DiscountText + "%" : "-", l.LineTotalText)).ToList(),
            SubtotalText, DiscountAmountText, TotalText, Fmt.Money(paid), Fmt.Money(remaining),
            Tafqeet.Amount(total.Piastres),
            Received is { } rr ? Fmt.Money(rr) : null, Change is { } ch ? Fmt.Money(ch) : null,
            BalanceNote: balanceNote, ShowDiscountColumn: hasDiscount, IsTraining: IsTrainingMode,
            FileStamp: Date.ToDateTime(PickedTime ?? TimeOnly.FromDateTime(LocalNow())));
    }

    private void PrintAction(bool silent)
    {
        if (lastPrintModel is null) { Report(true, "مفيش فاتورة مترحّلة تتطبع. رحّل الفاتورة الأول بـ F9."); return; }
        if (Printer is null) { Report(true, "الطباعة مش متاحة دلوقتي."); return; }
        try { if (silent) Printer.PrintSilent(lastPrintModel); else Printer.Preview(lastPrintModel); }
        catch (Exception ex) { Report(true, "الطباعة مقدرتش تكمل" + Alabed.Presentation.Core.Returns.ReturnsText.Detail(ex.Message) + ". اتأكد إن الطابعة شغالة وجرّب F12 تاني."); }
    }
    private Guid? postedInvoiceId;

    /// <summary>Open modal dialogs. The view shows them as centered overlays that leave the button bar visible.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasDialog)), NotifyPropertyChangedFor(nameof(HasNoDialog))] private QuickAddViewModel? quickAdd;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasDialog)), NotifyPropertyChangedFor(nameof(HasNoDialog))] private VoidDialogViewModel? voidDialog;
    public bool HasDialog => QuickAdd != null || VoidDialog != null || IsDraftListOpen || IsEditReasonOpen;
    /// <summary>The invoice behind an open dialog is disabled so Tab and Enter cannot reach it.</summary>
    public bool HasNoDialog => !HasDialog;

    public void OpenQuickAdd(string? barcode = null)
    {
        if (quickAddGateway is null) { Report(true, "إضافة الصنف السريعة مش متاحة دلوقتي."); return; }
        var q = new QuickAddViewModel(quickAddGateway, barcode);
        q.Cancelled += () => QuickAdd = null;
        q.Saved += async hit => { QuickAdd = null; await AddProductAsync(hit); SoundRequested?.Invoke(SoundKind.Success); };
        QuickAdd = q;
    }

    public async Task OpenVoidDialog()
    {
        if (postedInvoiceId is not { } id || PostedNumber is null) { Report(true, "مفيش فاتورة مترحّلة هنا تتلغي. افتحها من السجل الأول."); return; }
        if (IsEditingPosted) { Report(true, "انت في وضع التعديل. خلّص التعديل أو الغيه الأول وبعدين الغي الفاتورة."); return; }
        // Stage 9 (D1): ask whether money is allocated, so the dialog says what happens to it instead of a generic confirm.
        var hasPayments = await gateway.HasPaymentsAsync(id);
        var d = new VoidDialogViewModel(PostedNumber, async reason =>
        {
            await gateway.VoidAsync(id, reason);
            Report(false, hasPayments
                ? $"اتلغت فاتورة رقم {PostedNumber}. الجزء اللي كان متخصص لها رجع رصيد للعميل، والسند فاضل مسجل."
                : $"اتلغت فاتورة رقم {PostedNumber}. الأصل فاضل ظاهر والحركات اتعكست.");
            postedInvoiceId = null;
        }, hasPayments);
        d.Closed += () => VoidDialog = null;
        VoidDialog = d;
    }

    public ObservableCollection<SalesLineViewModel> Lines { get; } = new();
    public event Action<SoundKind>? SoundRequested;
    /// <summary>Raised when a scanned barcode is unknown: the host opens quick add with this barcode filled (PO-40/48).</summary>
    public event Action<string>? UnknownBarcode;

    /// <summary>Null = "عميل نقدي" (T-SAL-01b).</summary>
    [ObservableProperty] private Guid? customerId;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DateText))] private DateOnly date;
    /// <summary>dd/MM/yyyy for the date picker. A bad value is ignored (the picker only ever writes good ones).</summary>
    public string DateText { get => Alabed.Presentation.Core.Common.AppFormat.Date(Date); set { if (Alabed.Presentation.Core.Common.AppFormat.TryParseDate(value, out var d)) Date = d; } }
    /// <summary>12-hour time of the invoice ("2:30 م"), default = now, picked from the time field.</summary>
    [ObservableProperty] private string timeText = "";
    private TimeOnly? PickedTime => Alabed.Presentation.Core.Common.AppFormat.TryParseTime(TimeText, out var t) ? t : null;
    private DateTime LocalNow() { var n = now(); return n.Kind == DateTimeKind.Utc ? n.ToLocalTime() : n; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Total), nameof(DiscountAmount))] private long invoiceDiscountPercentHundredths;
    [ObservableProperty] private string receivedText = "";
    [ObservableProperty] private string statusMessage = "";
    [ObservableProperty] private bool isError;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPostedNumber)), NotifyPropertyChangedFor(nameof(LinesEditable))] private string? postedNumber;
    public bool HasPostedNumber => PostedNumber != null;
    [ObservableProperty] private bool isTrainingMode;
    /// <summary>T-SAL-09b: when cash received is below the total, true = the difference stays on the customer as credit, false = refuse. Decided: refused unless a named customer is picked (F7); the cash customer cannot carry credit.</summary>
    [ObservableProperty] private bool shortfallAsCredit;
    [ObservableProperty] private bool isConfirmingWalkInShortfall;
    [RelayCommand] private async Task PayFullAndPostAsync() { ReceivedText = ScaledNumber.FormatPlain(Total.Piastres, 2, true); IsConfirmingWalkInShortfall = false; await SaveAndPostAsync(); }
    [RelayCommand] private void CancelWalkInShortfall() => IsConfirmingWalkInShortfall = false;

    public Money Subtotal => Lines.Aggregate(Money.Zero, (a, l) => a + l.LineTotal);
    public Money DiscountAmount => DiscountMode == InvoiceDiscountMode.Amount
        ? Money.FromPiastres(Math.Min(InvoiceDiscountPiastres, Math.Max(0, Subtotal.Piastres)))
        : InvoicePricing.ComputeDiscount(Subtotal,
            InvoiceDiscountPercentHundredths > 0 ? DiscountKind.Percentage : DiscountKind.None, InvoiceDiscountPercentHundredths);
    public Money Total => Subtotal - DiscountAmount;

    public Money? Received => LineEntry.ParsePricePiastres(ReceivedText) is { } p && ReceivedText.Trim().Length > 0 ? Money.FromPiastres(p) : null;
    /// <summary>Derived only, never stored (DEF-44). Null when nothing is owed back; never negative (T-SAL-09b).</summary>
    public Money? Change => Received is { } r && r >= Total && Total.IsPositive ? r - Total : null;
    /// <summary>Draft: an empty paid box counts as nothing paid. Posting refuses an empty box (PO-53): the user must type 0 for no payment.</summary>
    public Money? Shortfall => Total.IsPositive && (Received ?? Money.Zero) < Total ? Total - (Received ?? Money.Zero) : null;
    public string RemainingText => Fmt.Money(Shortfall ?? Money.Zero);
    public bool HasRemaining => Shortfall is not null;

    partial void OnReceivedTextChanged(string value) { NotifyCash(); OnPropertyChanged(nameof(ShowMethodPicker)); }

    // ---- payment-method picker: where the received money goes. The cash method is preselected and always passed explicitly. ----
    public ObservableCollection<Returns.PaymentMethodOption> PaymentMethods { get; } = new();
    [ObservableProperty] private Returns.PaymentMethodOption? selectedMethod;
    private bool methodsLoaded;
    /// <summary>Shown only when some money is received and the host offered methods.</summary>
    public bool ShowMethodPicker => PaymentMethods.Count > 0 && Received is { } r && r.IsPositive;
    public async Task LoadPaymentMethodsAsync()
    {
        if (methodsLoaded) return;
        IReadOnlyList<Returns.PaymentMethodOption> list;
        try { list = await gateway.PaymentMethodsAsync(); } catch (DomainException) { return; }
        PaymentMethods.Clear(); foreach (var m in list) PaymentMethods.Add(m);
        methodsLoaded = true;
        SelectDefaultMethod();
        OnPropertyChanged(nameof(ShowMethodPicker));
    }
    /// <summary>The single cash method, nothing else. With none or several cash methods the user picks; no first-in-list guess.</summary>
    private void SelectDefaultMethod()
    {
        var cash = PaymentMethods.Where(m => m.IsCash).ToList();
        SelectedMethod = cash.Count == 1 ? cash[0] : null;
    }
    partial void OnCustomerIdChanged(Guid? value) { OnPropertyChanged(nameof(CustomerName)); _ = RefreshBalanceAsync(); }
    partial void OnInvoiceDiscountPercentHundredthsChanged(long value) { OnPropertyChanged(nameof(InvoiceDiscountText)); Recalc(); }
    private void Recalc()
    {
        foreach (var n in new[] { nameof(Subtotal), nameof(DiscountAmount), nameof(Total), nameof(SubtotalText), nameof(DiscountAmountText), nameof(TotalText) }) OnPropertyChanged(n);
        NotifyCash();
    }
    private void NotifyCash()
    {
        foreach (var n in new[] { nameof(Received), nameof(Change), nameof(Shortfall), nameof(ChangeText), nameof(ShortfallText), nameof(RemainingText), nameof(HasRemaining) }) OnPropertyChanged(n);
    }

    // Display strings (screen binds these; money/quantity stay integers underneath, PO-26)
    public string SubtotalText => Fmt.Money(Subtotal);
    public string DiscountAmountText => Fmt.Money(DiscountAmount);
    public string TotalText => Fmt.Money(Total);
    public string ChangeText => Fmt.Money(Change ?? Money.Zero);
    public string ShortfallText => Fmt.Money(Shortfall ?? Money.Zero);
    public string InvoiceDiscountText
    {
        get => Fmt.Percent(InvoiceDiscountPercentHundredths);
        set
        {
            var t = Alabed.Grid.InputText.Number(value?.Replace("%", "").Replace("٪", ""));
            if (string.IsNullOrWhiteSpace(t)) InvoiceDiscountPercentHundredths = 0;
            else if (decimal.TryParse(t, System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var d) && d is >= 0 and <= 100)
                InvoiceDiscountPercentHundredths = (long)Math.Round(d * 100m, 0, MidpointRounding.AwayFromZero);
            else { Report(true, "خصم الفاتورة لازم يكون نسبة من 0 إلى 100."); OnPropertyChanged(); }
        }
    }
    public sealed record CashButton(Money Amount, string Text);
    private string pickedCustomerName = "";
    public string CustomerName => CustomerId is null ? "عميل نقدي" : pickedCustomerName;

    // ---- F7: pick a registered customer (blank = walk-in cash customer) ----
    public System.Collections.ObjectModel.ObservableCollection<Parties.PartyRow> CustomerResults { get; } = new();
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanQuickAddCustomer))] private bool isPickingCustomer;
    [ObservableProperty] private string customerSearch = "";
    public bool HasPartyPicker => parties is not null;

    partial void OnCustomerSearchChanged(string value) { if (IsPickingCustomer) _ = SearchCustomersAsync(); }

    [RelayCommand]
    public async Task OpenCustomerPickerAsync()
    {
        if (parties is null || (PostedNumber is not null && !IsEditingPosted)) return;
        IsPickingCustomer = true; CustomerSearch = "";
        await SearchCustomersAsync();
    }

    private async Task SearchCustomersAsync()
    {
        if (parties is null) return;
        var list = await parties.SearchAsync(CustomerSearch, Alabed.Domain.Common.PartyType.Customer, false);
        CustomerResults.Clear(); foreach (var r in list) CustomerResults.Add(r);
        OnPropertyChanged(nameof(CanQuickAddCustomer));
    }

    [RelayCommand]
    private void PickCustomer(Parties.PartyRow? row)
    {
        if (row is null) return;
        pickedCustomerName = row.Name; CustomerId = row.Id; OnPropertyChanged(nameof(CustomerName));
        IsPickingCustomer = false; Report(false, $"العميل: {row.Name}. لو الاستلام أقل من الإجمالي فعّل \"الباقي آجل\".");
        _ = RefreshCustomerBriefAsync();   // E: show his latest invoices beside the name
    }

    /// <summary>E: brief of the picked customer's previous invoices (count, date, time, total). Hidden for the walk-in cash customer.</summary>
    public ObservableCollection<CustomerBriefItem> CustomerBriefItems { get; } = new();
    [ObservableProperty] private bool isShowingCustomerBrief;

    public async Task RefreshCustomerBriefAsync(CancellationToken ct = default)
    {
        var customerId = CustomerId;
        if (customerId is null) { CustomerBriefItems.Clear(); IsShowingCustomerBrief = false; return; }
        var rows = await gateway.CustomerBriefAsync(customerId.Value, ct);
        if (CustomerId != customerId) return;   // the picker moved on while we loaded
        CustomerBriefItems.Clear();
        foreach (var r in rows)
        {
            var number = r.Number is { } n ? $"فاتورة {n}" : "فاتورة بدون رقم";
            var when = r.Time is { } t ? $"{Alabed.Presentation.Core.Common.AppFormat.Date(r.Date)} {Alabed.Presentation.Core.Common.AppFormat.Time(t)}" : Alabed.Presentation.Core.Common.AppFormat.Date(r.Date);
            var items = r.ItemCount == 1 ? "صنف واحد" : r.ItemCount == 2 ? "صنفين" : r.ItemCount <= 10 ? $"{r.ItemCount} أصناف" : $"{r.ItemCount} صنف";
            CustomerBriefItems.Add(new CustomerBriefItem(r.InvoiceId, $"{number} — {when} — {items} — {Fmt.Money(r.Total)}"));
        }
        IsShowingCustomerBrief = CustomerBriefItems.Count > 0;
        if (IsBriefOpen) BriefHighlight = CustomerBriefItems.Count > 0 ? 0 : -1;
    }

    // ---- party-history dropdown (39725774/39728506): a button beside the customer opens a floating list; Up/Down moves, Enter opens the highlighted invoice. No fixed panel, no multi-select.
    [ObservableProperty] private bool isBriefOpen;
    [ObservableProperty] private int briefHighlight = -1;

    [RelayCommand]
    private void ToggleBrief()
    {
        IsBriefOpen = !IsBriefOpen;
        if (!IsBriefOpen) return;
        BriefHighlight = CustomerBriefItems.Count > 0 ? 0 : -1;
        if (CustomerId is null) Report(false, "اختار عميل الأول عشان تشوف فواتيره ورصيده.");
        else if (CustomerBriefItems.Count == 0) Report(false, "مفيش فواتير سابقة للعميل ده.");
    }

    /// <summary>Up/Down inside the brief dropdown.</summary>
    public void MoveBriefHighlight(int delta)
    {
        if (CustomerBriefItems.Count == 0) return;
        BriefHighlight = Math.Clamp(BriefHighlight + delta, 0, CustomerBriefItems.Count - 1);
    }

    /// <summary>Enter inside the brief dropdown: open the highlighted invoice in the read-only preview.</summary>
    public async Task OpenHighlightedBriefAsync()
    {
        if (BriefHighlight < 0 || BriefHighlight >= CustomerBriefItems.Count) return;
        await OpenBriefInvoiceAsync(CustomerBriefItems[BriefHighlight]);
    }

    /// <summary>E: a click on a brief row opens that invoice in the print preview (there is no posted-invoice edit screen yet).</summary>
    [RelayCommand]
    private async Task OpenBriefInvoiceAsync(CustomerBriefItem? row)
    {
        IsBriefOpen = false;
        if (row is null || Printer is null) return;
        var model = await gateway.BuildPostedPrintModelAsync(row.InvoiceId);
        if (model is null) { Report(true, "الفاتورة دي مش متاحة دلوقتي."); SoundRequested?.Invoke(SoundKind.Error); return; }
        Printer.Preview(model);
    }

    [RelayCommand]
    private void UseCashCustomer() { CustomerId = null; pickedCustomerName = ""; OnPropertyChanged(nameof(CustomerName)); IsPickingCustomer = false; CustomerBriefItems.Clear(); IsShowingCustomerBrief = false; IsBriefOpen = false; }
    [RelayCommand] private void ClosePicker() => IsPickingCustomer = false;

    // --- instant search from memory (PO-32/34): results update on every keystroke
    public ObservableCollection<ProductHit> SearchResults { get; } = new();
    [ObservableProperty] private string searchText = "";
    /// <summary>Stock balance of the last picked product, shown beside the search box (B). Base units.</summary>
    [ObservableProperty] private string pickedBalanceText = "";
    private int searchVersion;

    async partial void OnSearchTextChanged(string value)
    {
        var version = ++searchVersion;
        PickedBalanceText = "";
        if (string.IsNullOrWhiteSpace(value)) { SearchResults.Clear(); return; }
        var hits = await search.SearchAsync(value, 12);
        if (version != searchVersion) return;       // a newer keystroke already replaced this query
        SearchResults.Clear();
        foreach (var h in hits) SearchResults.Add(h);
    }

    /// <summary>▾ beside the product box: open the full product list.</summary>
    [RelayCommand]
    private async Task ListAllProductsAsync()
    {
        var hits = await search.ListAllAsync(100);
        SearchResults.Clear(); foreach (var h in hits) SearchResults.Add(h);
    }

    /// <summary>Enter in the search box: stage the top result in the add row (C), otherwise treat a numeric text as a scanned barcode (unknown barcode opens quick add).</summary>
    [RelayCommand]
    public async Task SubmitSearchAsync()
    {
        var text = SearchText.Trim();
        if (text.Length == 0) return;
        if (SearchResults.Count > 0 && !text.All(char.IsDigit)) { await BeginAddAsync(SearchResults[0]); return; }
        if (text.All(char.IsDigit)) { SearchText = ""; await ScanAsync(text); return; }
        Report(true, "مفيش صنف بالاسم ده. جرب كلمة تانية، أو أضف صنف جديد F6.");
        SoundRequested?.Invoke(SoundKind.Error);
    }

    [RelayCommand] private async Task PickResultAsync(ProductHit hit) => await BeginAddAsync(hit);

    // --- C: the add row. Product search stages the item here; الكمية and السعر are filled in the same row, then Enter adds the line.
    private ProductHit? pendingAdd;
    private IReadOnlyList<ProductHit> pendingUnits = [];
    /// <summary>Display of the staged product (name + unit).</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPendingAdd))] private string pendingProductText = "";
    [ObservableProperty] private string addQtyText = "1";
    [ObservableProperty] private string addPriceText = "";
    [ObservableProperty] private string addLineTotalText = "";
    public bool HasPendingAdd => pendingAdd is not null;

    /// <summary>Stage a picked product in the add row: balance beside it, suggested price prefilled, quantity 1.</summary>
    public async Task BeginAddAsync(ProductHit hit, IReadOnlyList<ProductHit>? sameProductUnits = null, CancellationToken ct = default)
    {
        SearchText = "";
        if (PostedNumber is not null && !IsEditingPosted) { Report(true, "الفاتورة اترحّلت ومينفعش تتعدل. استخدم مرتجع أو إلغاء الفاتورة."); SoundRequested?.Invoke(SoundKind.Error); return; }
        var canSell = await gateway.CheckWarehouseAsync(Warehouse.Id, hit.ProductId, 1m, hit.BasePerUnit, ct);   // B: a product at zero balance is not sold
        if (!canSell.Ok)
        {
            ClearPendingAdd();
            Report(true, canSell.Message ?? "الصنف ده مش متاح في المخزن.");
            SoundRequested?.Invoke(SoundKind.Error);
            return;
        }
        pendingAdd = hit; pendingUnits = sameProductUnits ?? [hit];
        PendingProductText = $"{hit.Name} ({hit.UnitName})";
        PickedBalanceText = $"الرصيد: {(canSell.OnHand / hit.BasePerUnit).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)} {hit.UnitName}";
        var suggestion = await gateway.SuggestPriceAsync(hit.ProductUnitId, CustomerId, ct);
        var price = suggestion?.Price ?? hit.DefaultPrice;
        AddQtyText = "1";
        AddPriceText = price is { } p ? Fmt.Money(p) : "";
        UpdateAddTotal();
    }

    partial void OnAddQtyTextChanged(string value) => UpdateAddTotal();
    partial void OnAddPriceTextChanged(string value) => UpdateAddTotal();

    private void UpdateAddTotal()
    {
        if (pendingAdd is null) { AddLineTotalText = ""; return; }
        var q = LineEntry.Parse(AddQtyText, pendingUnits.Select(u => u.UnitName));
        var p = LineEntry.ParsePricePiastres(AddPriceText);
        if (q is null || p is null) { AddLineTotalText = ""; return; }
        var (_, _, total) = InvoicePricing.ComputeLine(Quantity.FromThousandths(q.QuantityThousandths), Money.FromPiastres(p.Value), DiscountKind.None, 0);
        AddLineTotalText = Fmt.Money(total);
    }

    /// <summary>Enter on السعر (or the أضف button): add the staged line with the typed quantity and price, then back to the product box.</summary>
    [RelayCommand]
    private async Task CommitPendingAddAsync()
    {
        if (pendingAdd is not { } hit) return;
        if (PostedNumber is not null && !IsEditingPosted) { Report(true, "الفاتورة اترحّلت ومينفعش تتعدل. استخدم مرتجع أو إلغاء الفاتورة."); SoundRequested?.Invoke(SoundKind.Error); return; }
        var q = LineEntry.Parse(AddQtyText, pendingUnits.Select(u => u.UnitName));
        if (q is null) { Report(true, "مش فاهم الكمية المكتوبة. اكتب رقم، أو 3*100، أو 2علبة."); SoundRequested?.Invoke(SoundKind.Error); return; }
        var unit = q.UnitName is null ? hit : pendingUnits.First(u => u.UnitName == q.UnitName);
        Money? price = AddPriceText.Trim().Length == 0 ? null
            : LineEntry.ParsePricePiastres(AddPriceText) is { } pp ? Money.FromPiastres(pp)
            : null;
        if (price is null && AddPriceText.Trim().Length > 0) { Report(true, "السعر مش مفهوم. اكتب رقم زي 68.50."); SoundRequested?.Invoke(SoundKind.Error); return; }
        if (!await AddLineAsync(unit, pendingUnits, Quantity.FromThousandths(q.QuantityThousandths), price)) return;
        ClearPendingAdd();
    }

    /// <summary>Escape on the add row: drop the staged product.</summary>
    [RelayCommand]
    private void CancelPendingAdd() => ClearPendingAdd();

    private void ClearPendingAdd()
    {
        pendingAdd = null; pendingUnits = [];
        PendingProductText = ""; AddQtyText = "1"; AddPriceText = ""; AddLineTotalText = "";
        PickedBalanceText = "";
    }

    /// <summary>Shared line-add path: stock check with the exact quantity and unit factor, price suggestion when none is typed.</summary>
    private async Task<bool> AddLineAsync(ProductHit hit, IReadOnlyList<ProductHit>? sameProductUnits, Quantity quantity, Money? priceOverride, CancellationToken ct = default)
    {
        var totalBase = Lines.Where(l => l.Hit.ProductId == hit.ProductId).Sum(l => l.Quantity.ToUnits() * l.Hit.BasePerUnit)
                      + quantity.ToUnits() * hit.BasePerUnit;   // duplicate rows of one product count together (B)
        var canSell = await gateway.CheckWarehouseAsync(Warehouse.Id, hit.ProductId, totalBase / hit.BasePerUnit, hit.BasePerUnit, ct);   // B: no selling beyond the balance
        if (!canSell.Ok)
        {
            Report(true, canSell.Message ?? "الصنف ده مش متاح في المخزن.");
            SoundRequested?.Invoke(SoundKind.Error);
            return false;
        }
        var suggestion = priceOverride is null ? await gateway.SuggestPriceAsync(hit.ProductUnitId, CustomerId, ct) : null;   // PO-25: suggestion only, user can overtype
        var price = priceOverride ?? suggestion?.Price ?? hit.DefaultPrice ?? Money.Zero;
        var line = new SalesLineViewModel(hit, sameProductUnits ?? [hit], quantity, price);
        Lines.Add(line);
        if (hit.TracksExpiry) await LoadBatchesAsync(line, ct);
        lastScanLine = line;
        SoundRequested?.Invoke(SoundKind.Success);
        return true;
    }

    /// <summary>
    /// 10.3: a tracked item cannot be sold without a batch, so the line gets the batches that still hold stock in the
    /// chosen warehouse with the oldest expiry already selected. Nothing to pick for an item that does not track expiry.
    /// </summary>
    private async Task LoadBatchesAsync(SalesLineViewModel line, CancellationToken ct = default)
    {
        if (!line.TracksExpiry) return;
        if (Warehouse.Id is not { } warehouseId) return;
        try
        {
            var batches = Warehouse.Gateway is { } g ? await g.BatchesAsync(line.Hit.ProductId, warehouseId, ct) : [];
            Guid? pick = null;
            try { pick = (await gateway.SuggestBatchAsync(line.Hit.ProductId, warehouseId, ct))?.BatchId; } catch (NotSupportedException) { }
            line.SetBatches(batches, pick);
            if (batches.Count == 0) Report(true, $"\"{line.Name}\" بيتتبّع بالتشغيلة والصلاحية، ومفيش تشغيلة فيها رصيد في المخزن المختار.");
        }
        catch (DomainException ex) { Report(true, Alabed.Presentation.Core.Returns.ReturnsText.Arabic(ex.Message)); }
    }

    /// <summary>Global keys from the table that apply to this screen. Returns true when handled.</summary>
    public bool HandleAction(string actionId)
    {
        switch (actionId)
        {
            case "save-post": _ = SaveAndPostAsync(); return true;
            case "pick-customer": _ = OpenCustomerPickerAsync(); return true;
            case "quick-new-item": OpenQuickAdd(); return true;
            case "void-document": _ = OpenVoidDialog(); return true;
            case "print": PrintAction(false); return true;
            case "reprint": PrintAction(true); return true;
            case "cancel": return CancelTopmost();
            default: return false;
        }
    }

    /// <summary>Removes one line from a draft invoice (button on the row or the Delete key). A posted invoice is read-only.</summary>
    [RelayCommand]
    private void RemoveLine(SalesLineViewModel? line)
    {
        if (line is null) return;
        if (PostedNumber is not null && !IsEditingPosted) { Report(true, "الفاتورة اترحّلت ومينفعش تتعدل. استخدم مرتجع أو إلغاء الفاتورة."); return; }
        if (!Lines.Remove(line)) return;
        Report(false, $"اتشال \"{line.Name}\" من الفاتورة.");
    }

    /// <summary>True while lines can be edited: not after posting.</summary>
    public bool LinesEditable => PostedNumber is null || IsEditingPosted;


    public async Task AddProductAsync(ProductHit hit, IReadOnlyList<ProductHit>? sameProductUnits = null, CancellationToken ct = default)
    {
        if (!await AddLineAsync(hit, sameProductUnits, Quantity.FromUnits(1), null, ct)) { PickedBalanceText = ""; return; }
        var bal = await gateway.CheckWarehouseAsync(Warehouse.Id, hit.ProductId, 0m, 1m, ct);
        PickedBalanceText = $"الرصيد: {(bal.OnHand / hit.BasePerUnit).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)} {hit.UnitName}";
    }

    /// <summary>Scan: the same barcode twice within 2 seconds adds 1 to the same line (T-SAL-16a); unknown opens quick add (T-SAL-34a).</summary>
    public async Task ScanAsync(string barcode, CancellationToken ct = default)
    {
        barcode = barcode.Trim();
        var t = now();
        if (lastScanLine != null && barcode == lastScanCode && (t - lastScanAt).TotalSeconds <= 2 && Lines.Contains(lastScanLine))
        {
            lastScanLine.Quantity = Quantity.FromThousandths(lastScanLine.Quantity.Thousandths + 1000);
            lastScanAt = t; SoundRequested?.Invoke(SoundKind.Success); return;
        }
        var hit = await search.FindByBarcodeAsync(barcode, ct);
        if (hit is null)
        {
            Report(true, "الباركود ده مش متسجل. افتح إضافة صنف سريعة وكمّل بياناته.");
            SoundRequested?.Invoke(SoundKind.Error);
            UnknownBarcode?.Invoke(barcode);
            OpenQuickAdd(barcode);
            return;
        }
        await AddProductAsync(hit, null, ct);
        lastScanCode = barcode; lastScanAt = t;
    }

    /// <summary>Apply text typed in the quantity cell: "3", "3*100", "2علبة". Returns false (and reports) when not understood.</summary>
    public bool ApplyQuantityText(SalesLineViewModel line, string text)
    {
        var r = LineEntry.Parse(text, line.Units.Select(u => u.UnitName));
        if (r is null) { Report(true, "مش فاهم الكمية المكتوبة. اكتب رقم، أو 3*100، أو 2علبة."); SoundRequested?.Invoke(SoundKind.Error); return false; }
        var previous = line.Quantity;
        var previousHit = line.Hit;
        var previousPrice = line.Price;
        if (r.UnitName != null) line.SwitchUnit(line.Units.First(u => u.UnitName == r.UnitName));
        line.Quantity = Quantity.FromThousandths(r.QuantityThousandths);
        if (r.PricePiastres is { } p) line.Price = Money.FromPiastres(p);
        SoundRequested?.Invoke(SoundKind.Success);
        _ = VerifyLineStockAsync(line, previous, previousHit, previousPrice, ++line.EditVersion);
        return true;
    }

    /// <summary>B: a typed quantity beyond the balance is refused with the backend's message and the line goes back to its last accepted
    /// quantity AND unit AND price atomically (the unit carries the conversion factor; a typed price is part of the same edit).
    /// Duplicate rows of one product are checked TOGETHER (aggregate vs balance). A stale answer (a newer edit or a removed line) is ignored.</summary>
    private async Task VerifyLineStockAsync(SalesLineViewModel line, Quantity previous, ProductHit previousHit, Money previousPrice, long version)
    {
        var factor = line.Hit.BasePerUnit;
        var totalBase = Lines.Where(l => !ReferenceEquals(l, line) && l.Hit.ProductId == line.Hit.ProductId)
                             .Sum(l => l.Quantity.ToUnits() * l.Hit.BasePerUnit)
                      + line.Quantity.ToUnits() * factor;
        var pending = gateway.CheckWarehouseAsync(Warehouse.Id, line.Hit.ProductId, totalBase / factor, factor);
        // An already-complete answer is still delivered asynchronously: the optimistic edit must be visible first.
        var check = pending.IsCompleted ? await Deferred(pending) : await pending;
        if (!Lines.Contains(line) || line.EditVersion != version) return;   // removed, or a newer edit owns this line now
        if (check.Ok) return;
        if (!Equals(line.Hit, previousHit)) line.SwitchUnit(previousHit);
        line.Quantity = previous;
        line.Price = previousPrice;
        Report(true, check.Message ?? "الكمية دي مش متاحة في المخزن.");
        SoundRequested?.Invoke(SoundKind.Error);
    }

    private static async Task<(bool Ok, decimal OnHand, string? Message)> Deferred(Task<(bool Ok, decimal OnHand, string? Message)> t)
    { await Task.Delay(1); return await t; }

    /// <summary>One combined message for every problem (T-SAL-17a). Empty list = can save.</summary>
    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        if (Lines.Count == 0) { problems.Add("الفاتورة فاضية. أضف صنف واحد على الأقل."); return problems; }
        if (DiscountMode == InvoiceDiscountMode.Amount && InvoiceDiscountPiastres > Subtotal.Piastres) problems.Add("الخصم أكبر من إجمالي الفاتورة. اكتب خصم أقل.");
        var zeroQty = Lines.Select((l, i) => (l, n: i + 1)).Where(x => x.l.Quantity.IsZero || x.l.Quantity.IsNegative).Select(x => x.n).ToList();
        var zeroPrice = Lines.Select((l, i) => (l, n: i + 1)).Where(x => x.l.Price.IsZero).Select(x => x.n).ToList();
        if (zeroQty.Count > 0) problems.Add($"الكمية صفر في السطر {string.Join("، ", zeroQty)}. اكتب كمية أكبر من صفر.");
        if (zeroPrice.Count > 0) problems.Add($"السعر صفر في السطر {string.Join("، ", zeroPrice)}. اكتب السعر.");
        return problems;
    }

    public CreateSalesInvoiceInput BuildInput() => new(
        Date, CustomerId, null, Warehouse.Id, null, null,
        Lines.Select(l => new InvoiceLineInput(
            l.Hit.ProductId, l.Hit.ProductUnitId, l.Quantity.ToUnits(), l.Price.ToPounds(),
            l.DiscountPercentHundredths > 0 ? DiscountKind.Percentage : DiscountKind.None, l.DiscountPercentHundredths / 100m,
            BatchId: l.BatchId)).ToList(),
        DiscountMode == InvoiceDiscountMode.Amount
            ? (InvoiceDiscountPiastres > 0 ? DiscountKind.Amount : DiscountKind.None)
            : (InvoiceDiscountPercentHundredths > 0 ? DiscountKind.Percentage : DiscountKind.None),
        DiscountMode == InvoiceDiscountMode.Amount ? InvoiceDiscountPiastres / 100m : InvoiceDiscountPercentHundredths / 100m,
        Time: PickedTime);

    [RelayCommand]
    public async Task SaveDraftAsync()
    {
        var problems = Validate().Where(p => !p.Contains("المستلم")).ToList();   // received amount only matters when posting
        if (problems.Count > 0) { Report(true, string.Join(" ", problems)); SoundRequested?.Invoke(SoundKind.Error); return; }
        if (PostedNumber is not null) { Report(true, "الفاتورة دي اترحّلت. مينفعش تتحفظ كمسودة."); return; }
        try
        {
            var sig = Signature();
            if (currentDraftId is not null && sig == savedSignature) { Report(false, "المسودة دي محفوظة قبل كده ومفيش فيها أي تغيير."); return; }
            autosave?.Invalidate(); if (autosave is not null) await autosave.WaitIdleAsync();   // a manual save never races an in-flight autosave
            if (currentDraftId is { } existing) { await gateway.UpdateDraftAsync(existing, BuildInput()); Report(false, "اتحدّثت المسودة المحفوظة (نفس المسودة، مش نسخة جديدة)."); }
            else { currentDraftId = await gateway.SaveDraftAsync(BuildInput()); Report(false, "اتحفظت كمسودة. تلاقيها في زر المسودات."); }
            savedSignature = sig; OnPropertyChanged(nameof(IsDraft)); OnPropertyChanged(nameof(DraftBanner));
            if (AutosaveStore is not null) { var snap = BuildAutosaveSnapshot(); await AutosaveStore.SaveAsync(AutosaveScreen, JsonSerializer.Serialize(snap)); lastAutosavedSignature = AutosaveSignature(snap); }
            await RefreshDraftsAsync();
            SoundRequested?.Invoke(SoundKind.Success);
        }
        catch (DomainException ex) { Report(true, Returns.ReturnsText.Arabic(ex.Message)); SoundRequested?.Invoke(SoundKind.Error); }
    }

    /// <summary>F9: save and post. The posted number comes from the backend (PO-04, assigned at post).</summary>
    [RelayCommand]
    public async Task SaveAndPostAsync()
    {
        if (IsEditingPosted) { OpenEditReason(); return; }
        var problems = Validate();
        if (problems.Count > 0) { Report(true, string.Join(" ", problems)); SoundRequested?.Invoke(SoundKind.Error); return; }
        if (ReceivedText.Trim().Length == 0 || Received is null)
        { Report(true, "اكتب المبلغ المدفوع (اكتب 0 لو مفيش دفعة)."); SoundRequested?.Invoke(SoundKind.Error); return; }
        if (Shortfall is not null && CustomerId is null && !IsConfirmingWalkInShortfall)
        {
            // the cash customer cannot carry a debt: ask, in plain words, instead of posting
            IsConfirmingWalkInShortfall = true;
            Report(false, $"العميل نقدي ومش هيقدر يسيب باقي. المدفوع أقل من الإجمالي بـ {RemainingText} ج. تعتبره دفع كله، ولا ترجع تختار عميل (F7)؟");
            SoundRequested?.Invoke(SoundKind.Error); return;
        }
        IsConfirmingWalkInShortfall = false;
        await LoadPaymentMethodsAsync();
        if (Received is { } rcv && rcv.IsPositive && PaymentMethods.Count > 0 && SelectedMethod is null)
        { Report(true, "اختار الخزينة اللي العميل دفع فيها."); SoundRequested?.Invoke(SoundKind.Error); return; }
        try
        {
            autosave?.Invalidate(); if (autosave is not null) await autosave.WaitIdleAsync();   // a pending autosave never resurrects or interleaves with the post
            var id = currentDraftId is { } d0 ? await gateway.UpdateDraftAsync(d0, BuildInput()) : await gateway.SaveDraftAsync(BuildInput());
            currentDraftId = id;
            var result = await gateway.PostAsync(id, new PostSalesOptions(ReceivedAmount: Received?.ToPounds(), AllowCreditRemainder: CustomerId is not null, PaymentMethodId: Received is { } pr && pr.IsPositive ? SelectedMethod?.Id : null));
            postedInvoiceId = id; PostedNumber = result.Number; Warehouse.IsLocked = true; currentDraftId = null; savedSignature = null; OnPropertyChanged(nameof(IsDraft)); OnPropertyChanged(nameof(DraftBanner)); await RefreshDraftsAsync();
            InvalidateAutosave(true);   // posted work has nothing left to recover
            string? balanceNote = null;
            try { if (await gateway.GetBalanceNoteAsync(id) is { } bn) balanceNote = Fmt.BalanceNote(bn); }
            catch (DomainException) { /* the invoice prints without balance lines */ }
            lastPrintModel = BuildPrintModel(result.Number, balanceNote);
            await RefreshCreditOfferAsync();
            await RefreshInstallmentOfferAsync();
            await RefreshEditEligibilityAsync();
            var warn = result.Warnings.Select(WarningText).ToList();
            Report(false, $"اترحّلت فاتورة رقم {result.Number}." + (warn.Count > 0 ? " تنبيه: " + string.Join("، ", warn) : ""));
            SoundRequested?.Invoke(SoundKind.Success);
            if (SilentPrintOnPost || Settings?.Current.SilentPrintOnPost == true) PrintAction(true);
        }
        catch (DomainException ex) { Report(true, Returns.ReturnsText.Arabic(ex.Message)); SoundRequested?.Invoke(SoundKind.Error); }
    }

    // ---- "خصم من رصيد دائن" (PAY-05) ----
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasCreditOffer))] private string creditOfferText = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CreditConfirmText))] private bool isConfirmingCredit;
    public bool HasCreditOffer => CreditOfferText.Length > 0;
    private Money creditToApply;

    private async Task RefreshCreditOfferAsync()
    {
        CreditOfferText = ""; IsConfirmingCredit = false;
        if (postedInvoiceId is not { } id) return;
        try
        {
            if (await gateway.GetCreditOfferAsync(id) is { } offer && offer.Credit.Piastres > 0 && offer.Outstanding.Piastres > 0)
            {
                creditToApply = offer.Credit.Piastres < offer.Outstanding.Piastres ? offer.Credit : offer.Outstanding;
                CreditOfferText = $"للعميل رصيد دائن {Fmt.Money(offer.Credit)} ج، والمتبقي على الفاتورة {Fmt.Money(offer.Outstanding)} ج.";
            }
        }
        catch (DomainException) { /* no offer shown */ }
    }

    [RelayCommand] private void AskApplyCredit() { if (HasCreditOffer) IsConfirmingCredit = true; }
    [RelayCommand] private void CancelApplyCredit() => IsConfirmingCredit = false;
    public string CreditConfirmText => $"هيتخصم {Fmt.Money(creditToApply)} ج من رصيد العميل الدائن على الفاتورة دي، ومفيش فلوس بتتحرك. تكمّل؟";

    [RelayCommand]
    private async Task ConfirmApplyCreditAsync()
    {
        if (!IsConfirmingCredit || postedInvoiceId is not { } id) return;
        IsConfirmingCredit = false;
        try
        {
            var applied = await gateway.ApplyCreditAsync(id);
            Report(false, $"اتخصم {Fmt.Money(applied)} ج من رصيد العميل الدائن على فاتورة {PostedNumber}.");
            SoundRequested?.Invoke(SoundKind.Success);
        }
        catch (DomainException ex) { Report(true, Returns.ReturnsText.Arabic(ex.Message)); SoundRequested?.Invoke(SoundKind.Error); }
        await RefreshCreditOfferAsync();
    }

    public void NewInvoice()
    {
        Warehouse.NewDocument();
        InvalidateAutosave(true);   // starting over drops the recovery snapshot; an in-flight save aborts
        CreditOfferText = ""; IsConfirmingCredit = false; ResetInstallments();
        currentDraftId = null; savedSignature = null; OnPropertyChanged(nameof(IsDraft)); OnPropertyChanged(nameof(DraftBanner));
        ResetDiscount();
        Lines.Clear(); ReceivedText = ""; SelectDefaultMethod(); IsConfirmingWalkInShortfall = false; PostedNumber = null; postedInvoiceId = null; InvoiceDiscountPercentHundredths = 0; CustomerId = null; pickedCustomerName = ""; IsPickingCustomer = false; CustomerBriefItems.Clear(); IsShowingCustomerBrief = false; IsBriefOpen = false; OnPropertyChanged(nameof(CustomerName));
        lastScanLine = null; lastScanCode = null; StatusMessage = ""; IsError = false;
        Date = DateOnly.FromDateTime(LocalNow()); TimeText = Alabed.Presentation.Core.Common.AppFormat.Time(TimeOnly.FromDateTime(LocalNow()));   // a new invoice starts at the real date and time
        _ = RefreshDraftsAsync();   // the badge is right the first time the screen opens, not only after the first save
    }

    private void Report(bool error, string msg) { IsError = error; StatusMessage = msg; }

    internal static string WarningText(PostingWarning w) => w switch
    {
        PostingWarning.SaleBelowCost => "في صنف اتباع تحت التكلفة",
        PostingWarning.CreditLimitExceeded => "العميل عدّى حد الائتمان",
        PostingWarning.CostUnknown => "في صنف تكلفته غير معروفة فربح الأصناف المباعة مش دقيق",
        PostingWarning.NegativeStockAllowed => "المخزون في صنف نزل تحت الصفر",
        _ => w.ToString()
    };
}
