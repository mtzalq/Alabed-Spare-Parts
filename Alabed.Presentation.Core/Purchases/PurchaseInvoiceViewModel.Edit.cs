using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Alabed.Application;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Grid;
using Alabed.Presentation.Core.Revisions;
using Alabed.Presentation.Core.Sales;

namespace Alabed.Presentation.Core.Purchases;

/// <summary>Posted purchase invoice edit with revision history (backend v18). Same shape as the sales edit: a revision is written only when the user confirms with a reason.
/// v1 scope follows the backend: header fields, supplier change only with no payments, quantity increase, added lines. Anything else comes back as the backend's own Arabic refusal.</summary>
public sealed partial class PurchaseInvoiceViewModel
{
    private RevisionPanelViewModel? revisions;
    public RevisionPanelViewModel Revisions => revisions ??= new RevisionPanelViewModel(new PurchaseRevisionSource(gateway));

    private PostedPurchaseForEditData? editBase;
    private string? editBaseSignature;
    private IReadOnlyList<LineSnapshot> editBaseLines = [];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(PostedLocked)), NotifyPropertyChangedFor(nameof(CanShowEditButton)), NotifyPropertyChangedFor(nameof(HasEditBanner)), NotifyPropertyChangedFor(nameof(EditBannerText))] private bool isEditingPosted;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(EditAllowed)), NotifyPropertyChangedFor(nameof(HasEditDisabledReason)), NotifyPropertyChangedFor(nameof(EditDisabledReason))] private bool? canEditPosted;
    [ObservableProperty] private string editDisabledText = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowEditRefusalCard)), NotifyPropertyChangedFor(nameof(ShowStatusCard))] private bool isEditReasonOpen;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanConfirmEdit))] private string editReason = "";
    [ObservableProperty] private string editDiffSummary = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasEditRefusal)), NotifyPropertyChangedFor(nameof(ShowEditRefusalCard))] private string editRefusalText = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanConfirmEdit))] private bool isSubmittingEdit;

    public bool HasEditBanner => IsEditingPosted;
    public string EditBannerText => IsEditingPosted ? $"تعديل فاتورة شراء رقم {PostedNumber}. التعديل بيتسجّل في سجل، والفاتورة الأصلية بتفضل محفوظة." : "";
    public bool HasEditRefusal => EditRefusalText.Length > 0;
    /// <summary>While the reason dialog is open it is the only place a refusal or status shows; the cards behind it stay hidden.</summary>
    public bool ShowEditRefusalCard => HasEditRefusal && !IsEditReasonOpen;
    public bool ShowStatusCard => !IsEditReasonOpen && !string.IsNullOrEmpty(Message);
    public bool CanConfirmEdit => !string.IsNullOrWhiteSpace(EditReason) && !IsSubmittingEdit;
    public bool CanShowEditButton => PostedNumber is not null && !IsEditingPosted && postedInvoiceId is not null;
    public bool EditAllowed => CanEditPosted == true;
    public string EditDisabledReason => CanEditPosted == false ? EditDisabledText : "";
    public bool HasEditDisabledReason => CanEditPosted == false && EditDisabledText.Length > 0;

    /// <summary>Asks the backend (the real CanEdit call) whether this posted invoice may be edited right now.</summary>
    public async Task RefreshEditEligibilityAsync()
    {
        CanEditPosted = null; EditDisabledText = "";
        if (postedInvoiceId is not { } id) return;
        try
        {
            var e = await gateway.CanEditAsync(id);
            CanEditPosted = e.Allowed; EditDisabledText = e.Allowed ? "" : (e.Message ?? "مينفعش تعدّل الفاتورة دي.");
        }
        catch (NotSupportedException) { CanEditPosted = false; EditDisabledText = ""; }
        catch (Exception ex) when (ex is DomainException or InvalidOperationException) { CanEditPosted = false; EditDisabledText = "مقدرتش أتأكد إن الفاتورة تتعدل. جرّب تاني."; }
        await Revisions.LoadAsync(id);
    }

    /// <summary>Opens a stored posted purchase invoice read-only (edit button available), or straight into edit mode.</summary>
    public async Task OpenPostedAsync(Guid invoiceId, bool startEditing)
    {
        if (HasUnfinishedInvoice) { Report(true, "في فاتورة شغالة لسه متحفظتش. رحّلها أو امسحها الأول وبعدين افتح التعديل."); return; }
        PostedPurchaseForEditData data;
        try { data = await gateway.LoadPostedForEditAsync(invoiceId); }
        catch (NotSupportedException) { Report(true, "تعديل الفاتورة مش متاح في الإصدار ده."); return; }
        catch (DomainException ex) { Report(true, Returns.ReturnsText.Arabic(ex.Message)); return; }
        await ApplyPostedAsync(data);
        await RefreshEditEligibilityAsync();
        if (startEditing) await BeginEditAsync();
    }

    private async Task ApplyPostedAsync(PostedPurchaseForEditData d)
    {
        NewInvoice();
        IsEditingPosted = false;
        Warehouse.Restore(d.WarehouseId);
        DateText = d.Date.ToString(Alabed.Presentation.Core.Common.AppFormat.DatePattern, System.Globalization.CultureInfo.InvariantCulture);
        if (d.Time is { } t) TimeText = Alabed.Presentation.Core.Common.AppFormat.Time(t);
        SupplierName = d.SupplierName; SupplierId = d.SupplierId; SupplierSearch = d.SupplierName;
        SupplierInvoiceNumber = d.SupplierInvoiceNumber; Notes = d.Notes;
        ShippingText = d.Shipping.IsPositive ? ScaledNumber.FormatPlain(d.Shipping.Piastres, 2, true) : "";
        foreach (var l in d.Lines)
        {
            var units = await search.UnitsOfProductAsync(l.ProductId);
            var hit = units.FirstOrDefault(u => u.ProductUnitId == l.ProductUnitId) ?? new ProductHit(l.ProductId, l.ProductUnitId, l.ProductName, l.UnitName);
            var line = new PurchaseLineViewModel(hit) { LineId = l.LineId, Stored = l,
                QuantityText = ScaledNumber.FormatPlain(l.Quantity.Thousandths, 3, true), CostText = ScaledNumber.FormatPlain(l.Cost.Piastres, 2, true) };
            line.PropertyChanged += (_, _) => Recalc();
            Lines.Add(line);
        }
        for (var i = 0; i < Lines.Count; i++) Lines[i].Index = i + 1;
        PostedNumber = d.Number; postedInvoiceId = d.Id; Warehouse.IsLocked = true;
        PaidText = d.Paid.IsPositive ? ScaledNumber.FormatPlain(d.Paid.Piastres, 2, true) : "";
        Recalc();
        editBase = d; editBaseSignature = EditSignature(); editBaseLines = Snapshots();
        EditRefusalText = ""; EditReason = ""; IsEditReasonOpen = false;
        OnPropertyChanged(nameof(CanShowEditButton)); OnPropertyChanged(nameof(PostedLocked));
    }

    private string EditSignature() => string.Join("|", DateText, TimeText, SupplierId, SupplierInvoiceNumber.Trim(), Notes.Trim(), ShippingText.Trim(),
        string.Join(";", Lines.Select(l => $"{l.LineId}:{l.Hit.ProductUnitId}:{l.QuantityText.Trim()}:{l.CostText.Trim()}")));

    private IReadOnlyList<LineSnapshot> Snapshots() => Lines.Select((l, i) => new LineSnapshot(l.LineId?.ToString() ?? $"new-{i}", l.Name, l.Unit, l.Quantity.ToUnits(), l.Cost.Piastres, 0m, l.Total.Piastres)).ToList();

    [RelayCommand]
    public async Task BeginEditAsync()
    {
        if (postedInvoiceId is not { } id || IsEditingPosted) return;
        PostedPurchaseForEditData d;
        try { d = await gateway.LoadPostedForEditAsync(id); }
        catch (DomainException ex) { Report(true, Returns.ReturnsText.Arabic(ex.Message)); return; }
        if (!d.Eligibility.Allowed) { CanEditPosted = false; EditDisabledText = d.Eligibility.Message ?? ""; EditRefusalText = d.Eligibility.Message ?? "مينفعش تعدّل الفاتورة دي."; Report(true, EditRefusalText); return; }
        if (d.HeaderDiscountKind != DiscountKind.None && d.HeaderDiscountRaw != 0 || d.Lines.Any(l => l.DiscountKind != DiscountKind.None && l.DiscountRaw != 0))
        { EditRefusalText = "الفاتورة دي فيها خصم، وشاشة الشراء مش بتعرض الخصم، عشان كده مينفعش تتعدل من هنا. مفيش حاجة اتغيّرت في الفاتورة."; Report(true, EditRefusalText); return; }
        await ApplyPostedAsync(d);
        IsEditingPosted = true; CanEditPosted = true;
        Report(false, "وضع التعديل. زوّد كمية أو أضف صنف أو عدّل البيانات، وبعدين احفظ التعديل واكتب السبب.");
    }

    [RelayCommand]
    public async Task CancelEditAsync()
    {
        if (!IsEditingPosted || postedInvoiceId is not { } id) return;
        await ReloadStoredAsync(id);
        Report(false, "اتلغى التعديل. الفاتورة زي ما هي.");
    }

    private async Task ReloadStoredAsync(Guid id)
    {
        var d = await gateway.LoadPostedForEditAsync(id);
        await ApplyPostedAsync(d);
        await RefreshEditEligibilityAsync();
    }

    /// <summary>"احفظ التعديل": validates, then opens the reason box with a summary of what changes.</summary>
    public void OpenEditReason()
    {
        if (!IsEditingPosted) return;
        EditRefusalText = "";
        var problems = Validate().ToList();
        if (problems.Count > 0) { Report(true, string.Join(" ", problems)); return; }
        if (EditSignature() == editBaseSignature) { Report(true, "مفيش أي تغيير عن الفاتورة المحفوظة."); return; }
        var header = new List<FieldChange>();
        if (editBase is { } b)
        {
            Alabed.Grid.InputText.TryParseDate(DateText.Trim(), out var nd);
            if (b.Date != nd) header.Add(new FieldChange("التاريخ", Alabed.Presentation.Core.Common.AppFormat.Date(b.Date), Alabed.Presentation.Core.Common.AppFormat.Date(nd)));
            if (b.SupplierId != SupplierId) header.Add(new FieldChange("المورد", b.SupplierName, SupplierName));
            if (b.Shipping != Shipping) header.Add(new FieldChange("مصاريف الشحن", Fmt.Money(b.Shipping), Fmt.Money(Shipping)));
        }
        EditDiffSummary = RevisionDiffBuilder.Build(header, editBaseLines, Snapshots()).Summary + $". الإجمالي بعد التعديل: {Fmt.Money(Total)} ج.";
        IsEditReasonOpen = true;
    }

    [RelayCommand] private void CloseEditReason() { IsEditReasonOpen = false; }

    public EditPostedPurchaseInput BuildEditInput()
    {
        var b = editBase!;
        Alabed.Grid.InputText.TryParseDate(DateText.Trim(), out var date);
        return new EditPostedPurchaseInput(date, PickedTime, SupplierId!.Value, string.IsNullOrWhiteSpace(SupplierInvoiceNumber) ? null : SupplierInvoiceNumber.Trim(), b.DueDate,
            string.IsNullOrWhiteSpace(Notes) ? null : Notes.Trim(),
            Lines.Select(l => new EditPostedPurchaseLineInput(l.LineId, l.Hit.ProductId, l.Hit.ProductUnitId, l.Quantity.ToUnits(), l.Cost.ToPounds(),
                l.Stored?.DiscountKind ?? DiscountKind.None, (l.Stored?.DiscountRaw ?? 0) / 100m, l.Stored?.Description, l.Stored?.BatchNo, l.Stored?.ExpiryDate)).ToList(),
            Shipping.ToPounds(), b.HeaderDiscountKind, b.HeaderDiscountRaw / 100m);
    }

    [RelayCommand]
    public async Task ConfirmEditAsync()
    {
        if (!IsEditingPosted || postedInvoiceId is not { } id || editBase is null) return;
        var reason = EditReason.Trim();
        if (reason.Length == 0) { EditRefusalText = "لازم تكتب سبب التعديل."; return; }
        if (reason.Length > 500) { EditRefusalText = "سبب التعديل أطول من 500 حرف."; return; }
        IsSubmittingEdit = true; EditRefusalText = "";
        try
        {
            var outcome = await gateway.EditPostedAsync(id, BuildEditInput(), reason, editBase.Revision);
            if (!outcome.Succeeded && outcome.Refusal?.Code == PostedEditRefusalCode.StaleRevision)
            {
                // a newer revision exists: reload it and ask the user to redo the change; never resend over it silently
                var keep = EditReason;
                await ApplyPostedAsync(await gateway.LoadPostedForEditAsync(id));
                IsEditingPosted = true; EditReason = keep;
                await Revisions.LoadAsync(id);
                EditRefusalText = "الفاتورة اتعدّلت من مكان تاني وانت بتعدّل. رجّعتها زي ما هي دلوقتي. راجع التغييرات واعمل التعديل تاني.";
                Report(false, ""); return;   // the dialog shows it once; no second card
            }
            if (!outcome.Succeeded)
            {
                EditRefusalText = outcome.Refusal?.Message ?? "التعديل اترفض.";
                Report(false, ""); return;   // shown once, in the dialog
            }
            IsEditReasonOpen = false; EditReason = "";
            await ReloadStoredAsync(id);
            Report(false, $"اتسجّل تعديل رقم {outcome.NewRevisionNo} على فاتورة الشراء {PostedNumber}.");
        }
        catch (DomainException ex) { EditRefusalText = Returns.ReturnsText.Arabic(ex.Message); Report(false, ""); }
        finally { IsSubmittingEdit = false; }
    }
}
