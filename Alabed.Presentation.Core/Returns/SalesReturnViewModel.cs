using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Alabed.Application;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Returns;
using Alabed.Domain.Services;
using Alabed.Grid;
using Alabed.Presentation.Core.Sales;

namespace Alabed.Presentation.Core.Returns;

/// <summary>One line of a posted invoice that can come back (RET-02). Returned = already returned, in the line's own unit.</summary>
public sealed record ReturnableLine(Guid LineId, Guid ProductId, Guid ProductUnitId, string Name, string UnitName,
    Quantity Sold, Quantity Returned, Money UnitPrice, DiscountKind DiscountKind, long DiscountValue);

public sealed record ReturnableInvoice(Guid Id, string Number, Guid CustomerId, string CustomerName, Guid? WarehouseId, IReadOnlyList<ReturnableLine> Lines);

public sealed record PaymentMethodOption(Guid Id, string Name, bool IsCash, bool IsActive = true);

/// <summary>One row of the return-source picker (DEF-141): a posted invoice with something left to return.</summary>
public sealed record ReturnPreviewData(Money Total, IReadOnlyList<Money>? ItemShares);

public sealed record InvoicePick(string Number, string DateText, string PartyName, string TotalText, string PaidText, int LineCount);

public interface ISalesReturnGateway
{
    Task<ReturnableInvoice?> FindInvoiceAsync(string number, CancellationToken ct = default);
    /// <summary>Posted invoices that still have something to return, newest first; text filters by number.</summary>
    Task<IReadOnlyList<InvoicePick>> SearchInvoicesAsync(string? numberContains, CancellationToken ct = default);
    Task<IReadOnlyList<PaymentMethodOption>> PaymentMethodsAsync(CancellationToken ct = default);
    /// <summary>Creates the draft and posts it in one go. Returns the return number.</summary>
    Task<string> CreateAndPostAsync(CreateSalesReturnInput input, PostReturnOptions options, CancellationToken ct = default);
    /// <summary>Backend total of the return as it would post (net of the header-discount share). Null when the host cannot preview; the screen then shows its own sum. Persists nothing.</summary>
    Task<Money?> PreviewTotalAsync(CreateSalesReturnInput input, CancellationToken ct = default) => Task.FromResult<Money?>(null);
    /// <summary>Total plus each line's share (net of the header discount), in input line order. Default: the total only, no shares.</summary>
    async Task<ReturnPreviewData?> PreviewAsync(CreateSalesReturnInput input, CancellationToken ct = default)
        => await PreviewTotalAsync(input, ct) is { } t ? new ReturnPreviewData(t, null) : null;
    /// <summary>PO-21: void a posted return by its number, with a reason. A cash refund voucher is voided with it.</summary>
    Task VoidAsync(string returnNumber, string reason, CancellationToken ct = default);
    /// <summary>Supplier returns: the valuation-variance note of a posted return (any age), or null when there is nothing to say. Sales returns have none.</summary>
    Task<string?> GetValuationVarianceNoteAsync(string returnNumber, CancellationToken ct = default) => Task.FromResult<string?>(null);
}

public sealed partial class ReturnLineViewModel(ReturnableLine line) : ObservableObject
{
    public ReturnableLine Line { get; } = line;
    public string Name => Line.Name;
    public string UnitName => Line.UnitName;
    public Quantity Remaining => Line.Sold - Line.Returned;
    public string SoldText => Fmt.Qty(Line.Sold);
    public string ReturnedText => Fmt.Qty(Line.Returned);
    public string RemainingText => Fmt.Qty(Remaining);
    public string PriceText => Fmt.Money(Line.UnitPrice);

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Quantity)), NotifyPropertyChangedFor(nameof(LineTotal)), NotifyPropertyChangedFor(nameof(LineTotalText))]
    private string quantityText = "";

    /// <summary>Null when the text is not a valid non-negative number.</summary>
    public Quantity? Quantity
        => string.IsNullOrWhiteSpace(QuantityText) ? Domain.Common.Quantity.Zero
         : ScaledNumber.TryParse(QuantityText.Trim(), 3, out var t) && t >= 0 ? Domain.Common.Quantity.FromThousandths(t) : null;

    /// <summary>Price and discount come from the original line (T-RET-02b), so the total is what the customer paid for those pieces.</summary>
    public Money LineTotal => Quantity is { } q
        ? InvoicePricing.ComputeLine(q, Line.UnitPrice, Line.DiscountKind, Line.DiscountValue).LineTotal : Money.Zero;
    /// <summary>The backend's value of this line net of the header-discount share. Null until the preview answers (then the gross value is shown).</summary>
    public Money? NetValue { get; private set; }
    public void SetNet(Money? v) { NetValue = v; OnPropertyChanged(nameof(LineTotalText)); }
    public string LineTotalText => Fmt.Money(NetValue ?? LineTotal);
}

/// <summary>Sales return from a posted invoice (RET-01..07). Pick the invoice by number, type the quantities coming back, choose the settlement and a reason, post.</summary>
public partial class SalesReturnViewModel(ISalesReturnGateway gateway, Func<DateTime>? clock = null) : ObservableObject
{
    private readonly Func<DateTime> now = clock ?? (() => DateTime.Now);
    private ReturnableInvoice? invoice;

    // Wording differs for the supplier return (PurchaseReturnViewModel overrides these).
    public virtual string ScreenTitle => "مرتجع مبيعات";
    public virtual string PartyLabel => "العميل";
    public virtual string CreditLabel => "رصيد دائن للعميل";
    protected virtual string CreditDone => "ورصيد دائن للعميل.";
    protected virtual string VoidedStockText => "الأصناف رجعت خارجة من المخزن";
    protected virtual string VoidedBalanceText => " ورصيد العميل رجع زي ما كان.";
    protected virtual string NotFoundText(string number) => $"مفيش فاتورة مترحّلة برقم {number}. اتأكد من الرقم المطبوع على الفاتورة.";
    protected virtual CreateSalesReturnInput BuildInput(ReturnableInvoice inv, List<ReturnLineViewModel> picked, DateOnly date)
        => new(date, inv.CustomerId, Warehouse.Id ?? inv.WarehouseId, inv.Id, null,
            picked.Select(l => new SalesReturnLineInput(l.Line.LineId, l.Line.ProductId, l.Line.ProductUnitId, l.Quantity!.Value.ToUnits(), null)).ToList());

    public Alabed.Presentation.Core.Common.WarehouseSelection Warehouse { get; } = new();
    public bool HasWarehouseMismatch => invoice?.WarehouseId is { } source && Warehouse.Id is { } chosen && source != chosen;
    public string WarehouseMismatchMessage => HasWarehouseMismatch ? "المرتجع على مخزن مختلف عن مخزن الفاتورة الأصلية" : "";
    private bool warehouseNoticeHooked;
    private void HookWarehouseNotice()
    {
        if (warehouseNoticeHooked) return;
        warehouseNoticeHooked = true;
        Warehouse.PropertyChanged += (_, _) => { OnPropertyChanged(nameof(HasWarehouseMismatch)); OnPropertyChanged(nameof(WarehouseMismatchMessage)); };
    }

    public ObservableCollection<ReturnLineViewModel> Lines { get; } = new();
    public ObservableCollection<PaymentMethodOption> PaymentMethods { get; } = new();
    public ObservableCollection<InvoicePick> Candidates { get; } = new();
    [ObservableProperty] private InvoicePick? selectedCandidate;
    [ObservableProperty] private string candidatesHint = "";

    /// <summary>Line on the posted return document: the backend's valuation-variance note, null/empty = nothing to show.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasVarianceNote))] private string varianceNote = "";
    public bool HasVarianceNote => VarianceNote.Length > 0;

    [ObservableProperty] private string invoiceNumberText = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasInvoice))] private string invoiceTitle = "";
    [ObservableProperty] private string reason = "";
    [ObservableProperty] private bool cashRefund;
    [ObservableProperty] private PaymentMethodOption? selectedPaymentMethod;
    [ObservableProperty] private string totalText = "0.00";
    [ObservableProperty] private string message = "";
    [ObservableProperty] private bool isError;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanEdit))] private bool isPosted;
    [ObservableProperty] private string? postedNumber;
    [ObservableProperty] private string voidReason = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanVoid))] private bool isVoided;
    public bool CanVoid => IsPosted && !IsVoided;

    public bool HasInvoice => invoice is not null;
    public bool CanEdit => HasInvoice && !IsPosted;

    private void Report(bool error, string text) { IsError = error; Message = text; }

    [RelayCommand]
    public async Task LoadAsync()
    {
        var number = InvoiceNumberText?.Trim() ?? "";
        if (number.Length == 0) { await SearchAsync(); Report(false, "اختار الفاتورة من القايمة أو اكتب رقمها."); return; }
        ReturnableInvoice? found;
        try { found = await gateway.FindInvoiceAsync(number); }
        catch (DomainException ex) { Report(true, Arabic(ex.Message)); return; }
        if (found is null) { Report(true, NotFoundText(number)); return; }
        if (found.Lines.All(l => l.Sold - l.Returned <= Quantity.Zero)) { Report(true, "الفاتورة دي اتعمل مرتجع لكل أصنافها قبل كده."); return; }
        HookWarehouseNotice();
        invoice = found;
        await Warehouse.LoadAsync();
        Warehouse.Restore(found.WarehouseId); Warehouse.IsLocked = false;
        OnPropertyChanged(nameof(HasWarehouseMismatch)); OnPropertyChanged(nameof(WarehouseMismatchMessage));
        Lines.Clear();
        foreach (var l in found.Lines) { var vm = new ReturnLineViewModel(l); vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ReturnLineViewModel.QuantityText)) Recalc(); }; Lines.Add(vm); }
        if (PaymentMethods.Count == 0)
        {
            foreach (var m in await gateway.PaymentMethodsAsync()) PaymentMethods.Add(m);
            if (SelectedPaymentMethod is null) { var cash = PaymentMethods.Where(m => m.IsCash).ToList(); SelectedPaymentMethod = cash.Count == 1 ? cash[0] : null; }   // only the single cash method; never first-in-list
        }
        IsPosted = false; IsVoided = false; PostedNumber = null; VarianceNote = ""; Reason = ""; CashRefund = false;
        InvoiceTitle = $"فاتورة رقم {found.Number} · {PartyLabel}: {found.CustomerName}";
        OnPropertyChanged(nameof(HasInvoice)); OnPropertyChanged(nameof(CanEdit));
        Recalc();
        Report(false, "اكتب الكمية الراجعة قدام كل صنف. السعر والخصم من الفاتورة الأصلية.");
    }

    /// <summary>Fills the picker with returnable invoices; the number box filters it.</summary>
    [RelayCommand]
    public async Task SearchAsync()
    {
        try
        {
            var rows = await gateway.SearchInvoicesAsync(InvoiceNumberText?.Trim());
            Candidates.Clear();
            foreach (var r in rows) Candidates.Add(r);
            CandidatesHint = rows.Count == 0 ? "مفيش فواتير مترحّلة لسه فيها حاجة ترجع." : $"{rows.Count} فاتورة. دوس مرتين على الفاتورة عشان تفتحها.";
        }
        catch (DomainException ex) { Report(true, Arabic(ex.Message)); }
    }

    [RelayCommand]
    public async Task PickAsync(InvoicePick? pick)
    {
        pick ??= SelectedCandidate;
        if (pick is null) return;
        InvoiceNumberText = pick.Number;
        await LoadAsync();
    }

    private void Recalc()
    {
        TotalText = Fmt.Money(Money.FromPiastres(Lines.Sum(l => l.LineTotal.Piastres)));   // own sum until the backend answers
        foreach (var l in Lines) l.SetNet(null);
        TotalPending = Lines.Any(l => l.Quantity is { } q && q > Quantity.Zero);
        _ = RefreshTotalAsync();
    }

    private int totalVersion;
    /// <summary>True while the shown total is only the screen's own sum (the backend has not answered, or failed): the chip says so.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(TotalNote))] private bool totalPending;
    public string TotalNote => TotalPending ? "(لسه ما اتحسبتش من النظام)" : "";
    /// <summary>Asks the backend for the real total and shows it. A failed or unavailable preview keeps the own sum. Only the latest ask may write.</summary>
    public async Task RefreshTotalAsync()
    {
        var version = ++totalVersion;
        if (invoice is null || IsPosted) return;
        var picked = Lines.Where(l => l.Quantity is { } q && q > Quantity.Zero && q <= l.Remaining).ToList();
        if (picked.Count == 0) return;
        try
        {
            if (await gateway.PreviewAsync(BuildInput(invoice, picked, DateOnly.FromDateTime(now()))) is { } p && version == totalVersion && !IsPosted)
            {
                TotalText = Fmt.Money(p.Total); TotalPending = false;
                if (p.ItemShares is { } sh && sh.Count == picked.Count) for (var i = 0; i < picked.Count; i++) picked[i].SetNet(picked[i].LineTotal - sh[i]);   // ItemShares are each line's share of the header DISCOUNT
            }
        }
        catch (DomainException) { /* keep the own sum (marked as not calculated); the post gives the real refusal */ }
    }

    [RelayCommand]
    public async Task PostAsync()
    {
        if (invoice is null || IsPosted) return;
        var problems = new List<string>();
        var picked = new List<ReturnLineViewModel>();
        for (var i = 0; i < Lines.Count; i++)
        {
            var l = Lines[i];
            if (l.Quantity is not { } q) { problems.Add($"السطر {i + 1}: الكمية لازم تكون رقم."); continue; }
            if (q == Quantity.Zero) continue;
            if (q > l.Remaining) { problems.Add($"السطر {i + 1} ({l.Name}): المتبقي للمرتجع {l.RemainingText} بس."); continue; }
            picked.Add(l);
        }
        if (problems.Count == 0 && picked.Count == 0) problems.Add("اكتب كمية راجعة لصنف واحد على الأقل.");
        if (string.IsNullOrWhiteSpace(Reason)) problems.Add("اكتب سبب المرتجع.");
        if (CashRefund && SelectedPaymentMethod is null) problems.Add("اختار طريقة الرد النقدي.");
        if (problems.Count > 0) { Report(true, string.Join(" ", problems)); return; }

        await RefreshTotalAsync();
        var input = BuildInput(invoice, picked, DateOnly.FromDateTime(now()));
        var options = new PostReturnOptions(CashRefund ? RefundMethod.CashRefund : RefundMethod.CreditBalance, Reason.Trim(), CashRefund ? SelectedPaymentMethod!.Id : null);
        try
        {
            PostedNumber = await gateway.CreateAndPostAsync(input, options);
            Warehouse.IsLocked = true;
            IsPosted = true; IsVoided = false; VoidReason = ""; OnPropertyChanged(nameof(CanVoid));
            VarianceNote = await LoadVarianceNoteAsync(PostedNumber);
            Report(false, $"اترحّل مرتجع رقم {PostedNumber} بقيمة {TotalText} ج " + (CashRefund ? "ورد نقدي." : CreditDone) + (HasVarianceNote ? " " + VarianceNote : ""));
        }
        catch (DomainException ex) { Report(true, Arabic(ex.Message)); }
    }

    /// <summary>The note is read after the post and never undoes it: a failed read just shows no note. The text is the backend's own wording, shown as it is.</summary>
    private async Task<string> LoadVarianceNoteAsync(string number)
    {
        try { return (await gateway.GetValuationVarianceNoteAsync(number)) ?? ""; }
        catch (Exception) { return ""; }
    }

    [RelayCommand]
    public async Task VoidAsync()
    {
        if (!IsPosted || IsVoided || PostedNumber is null) return;
        if (string.IsNullOrWhiteSpace(VoidReason)) { Report(true, "اكتب سبب إلغاء المرتجع."); return; }
        try
        {
            await gateway.VoidAsync(PostedNumber, VoidReason.Trim());
            IsVoided = true;
            Report(false, $"اتلغى مرتجع رقم {PostedNumber}. " + VoidedStockText + (CashRefund ? " وسند الرد النقدي اتلغى معاه." : VoidedBalanceText));
        }
        catch (DomainException ex) { Report(true, Arabic(ex.Message)); }
    }

    /// <summary>Back-end messages are mostly Arabic; anything else gets a plain Arabic lead-in so the owner knows what to do (GEN-18).</summary>
    internal static string Arabic(string msg) => ReturnsText.Arabic(msg);

    [RelayCommand]
    public void NewReturn()
    {
        Warehouse.NewDocument();
        invoice = null; OnPropertyChanged(nameof(HasWarehouseMismatch)); OnPropertyChanged(nameof(WarehouseMismatchMessage)); Lines.Clear(); InvoiceNumberText = ""; InvoiceTitle = ""; Reason = ""; CashRefund = false; TotalText = "0.00";
        IsPosted = false; PostedNumber = null; VarianceNote = ""; Message = ""; IsError = false;
        OnPropertyChanged(nameof(HasInvoice)); OnPropertyChanged(nameof(CanEdit));
    }

    /// <summary>Opened from the sales screen: pre-fills the number and loads it.</summary>
    public async Task OpenForInvoiceAsync(string number) { NewReturn(); InvoiceNumberText = number; await LoadAsync(); }
}

/// <summary>
/// The one place back-end refusals become screen text (GEN-18, DEF-100): requirement codes like (RET-06) are removed,
/// known English refusals get a plain Egyptian Arabic sentence, and anything else unknown gets a generic Arabic line.
/// Raw English or codes never reach the owner.
/// </summary>
public static class ReturnsText
{
    private const string Generic = "العملية اترفضت. راجع البيانات وجرّب تاني.";
    private static readonly System.Text.RegularExpressions.Regex Code = new(
        @"\s*\(\s*[A-Z][A-Za-z]*(?:-[A-Za-z0-9]+)+(?:\s*[,،]\s*[A-Z][A-Za-z]*(?:-[A-Za-z0-9]+)+)*\s*\)", System.Text.RegularExpressions.RegexOptions.Compiled);

    private static readonly (System.Text.RegularExpressions.Regex Pattern, string Arabic)[] Known = Build(
        ("Cannot void an invoice with payments", "الفاتورة دي عليها مدفوعات. الغي سندات الدفع المرتبطة بيها الأول وبعدين الغيها."),
        ("Void reason is required", "اكتب سبب الإلغاء."),
        ("Only a posted (invoice|return) can be voided", "المستند ده مش مترحّل فمينفعش يتلغي."),
        ("already voided", "المستند ده اتلغى قبل كده."),
        ("^Full cash payment requires a payment method", "اختار طريقة الدفع (خزينة أو بنك) الأول."),
        ("Cash refund requires a payment method", "اختار طريقة الرد النقدي الأول."),
        ("Choose how to settle the return", "اختار الرد: رصيد دائن ولا رد نقدي."),
        ("A return needs at least one line|Cannot post an empty return|Cannot post an invoice without lines", "ضيف صنف واحد على الأقل الأول."),
        ("A return can link only to a posted invoice", "المرتجع بيترتبط بفاتورة مترحّلة بس."),
        ("(Original )?invoice not found|Invoice not found|Return not found|Sales invoice not found|Purchase invoice not found|Payment not found", "المستند ده مش موجود. اتأكد من الرقم وجرّب تاني."),
        ("Product not found|Unit not found|Party not found", "الصنف أو الطرف ده مش موجود. اتأكد وجرّب تاني."),
        ("Product code already exists|Party code already exists", "الكود ده مستخدم قبل كده. اكتب كود تاني."),
        ("Allocation exceeds the invoice remaining", "المبلغ أكبر من المتبقي على الفاتورة."),
        ("Allocations cannot exceed the payment amount", "المبلغ الموزع أكبر من قيمة السند."),
        ("Paid amount must be between zero and", "المبلغ المدفوع لازم يكون بين صفر وإجمالي الفاتورة."),
        ("Cash received cannot be negative", "النقدي المستلم مينفعش يكون بالسالب."),
        ("(Expense|Payment|Cheque|Line|Allocation) (amount|quantity) must be greater than zero|Movement quantity cannot be zero|Line quantity must be greater than zero", "اكتب مبلغ أو كمية أكبر من صفر."),
        ("cannot be negative", "القيمة دي مينفعش تكون بالسالب."),
        ("Discount percentage cannot exceed 100", "نسبة الخصم مينفعش تعدّي ١٠٠٪."),
        ("Cheque number is required", "اكتب رقم الشيك."),
        ("Bank name is required", "اكتب اسم البنك."),
        ("Category is required", "اختار البند."),
        ("Payment method is required|Payment method name is required", "اختار طريقة الدفع."),
        ("Warehouse is required", "اختار المخزن."),
        ("Customer is required", "اختار العميل."),
        ("Supplier is required|A purchase invoice cannot be posted without a supplier", "اختار المورد."),
        ("Batch number and expiry are required", "اكتب رقم التشغيلة وتاريخ الصلاحية للصنف ده."),
        ("Cannot (\\w+) unless", "المستند ده اترحّل ومينفعش يتعدل. لو في غلط الغيه واعمل واحد جديد."),
        ("The selected unit does not belong to the product", "الوحدة دي مش تبع الصنف ده."),
        ("is required\\.?$", "في بيان ناقص. راجع الخانات وجرّب تاني."));

    private static (System.Text.RegularExpressions.Regex, string)[] Build(params (string, string)[] rules)
        => rules.Select(r => (new System.Text.RegularExpressions.Regex(r.Item1, System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled), r.Item2)).ToArray();

    /// <summary>For "something failed" sentences that append the system reason: gives ": reason" only when the reason is Arabic, with codes removed; English system text is dropped.</summary>
    public static string Detail(string? msg)
    {
        if (string.IsNullOrWhiteSpace(msg)) return "";
        var shown = Arabic(msg);
        return shown == Generic ? "" : ": " + shown;
    }

    public static string Arabic(string msg)
    {
        msg ??= "";
        if (msg.Count(c => c is >= '\u0600' and <= '\u06FF') <= msg.Count(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z'))
        {
            foreach (var (re, ar) in Known) if (re.IsMatch(msg)) return re.Match(msg).Result(ar);
            return Generic;
        }
        var clean = Code.Replace(msg, "");
        return System.Text.RegularExpressions.Regex.Replace(clean, @"\s+([.،:])", "$1").Trim();
    }

}
