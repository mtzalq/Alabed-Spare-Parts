using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Alabed.Application;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Grid;
using Alabed.Presentation.Core.Revisions;

namespace Alabed.Presentation.Core.Sales;

/// <summary>Posted-invoice edit with revision history (backend v18). The edit is a separate path from cancel-with-reason.
/// No autosave, no drafts here: the invoice is already posted, a revision is written only when the user confirms with a reason.</summary>
public sealed partial class SalesInvoiceViewModel
{
    private RevisionPanelViewModel? revisions;
    public RevisionPanelViewModel Revisions => revisions ??= new RevisionPanelViewModel(new SalesRevisionSource(gateway));

    private PostedForEditData? editBase;          // what the stored invoice looked like when edit mode began (and the revision we expect)
    private string? editBaseSignature;
    private IReadOnlyList<LineSnapshot> editBaseLines = [];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(LinesEditable)), NotifyPropertyChangedFor(nameof(CanShowEditButton)), NotifyPropertyChangedFor(nameof(EditBannerText)), NotifyPropertyChangedFor(nameof(HasEditBanner))] private bool isEditingPosted;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanShowEditButton)), NotifyPropertyChangedFor(nameof(EditDisabledReason)), NotifyPropertyChangedFor(nameof(HasEditDisabledReason))] private bool? canEditPosted;
    [ObservableProperty] private string editDisabledText = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasDialog)), NotifyPropertyChangedFor(nameof(HasNoDialog))] private bool isEditReasonOpen;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanConfirmEdit))] private string editReason = "";
    [ObservableProperty] private string editDiffSummary = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasEditRefusal))] private string editRefusalText = "";
    [ObservableProperty] private bool isSubmittingEdit;

    public bool HasEditBanner => IsEditingPosted;
    public string EditBannerText => IsEditingPosted ? $"تعديل فاتورة رقم {PostedNumber}. التعديل بيتسجّل في سجل، والفاتورة الأصلية بتفضل محفوظة." : "";
    public bool HasEditRefusal => EditRefusalText.Length > 0;
    public bool CanConfirmEdit => !string.IsNullOrWhiteSpace(EditReason) && !IsSubmittingEdit;
    /// <summary>The edit button shows on a posted invoice that is not already being edited. It is enabled only when the backend says edit is allowed.</summary>
    public bool CanShowEditButton => PostedNumber is not null && !IsEditingPosted && postedInvoiceId is not null;
    public bool EditAllowed => CanEditPosted == true;
    public string EditDisabledReason => CanEditPosted == false ? EditDisabledText : "";
    public bool HasEditDisabledReason => CanEditPosted == false && EditDisabledText.Length > 0;

    partial void OnIsEditingPostedChanged(bool value) { OnPropertyChanged(nameof(LinesEditable)); }
    partial void OnCanEditPostedChanged(bool? value) { OnPropertyChanged(nameof(EditAllowed)); }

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
        OnPropertyChanged(nameof(EditAllowed));
        if (postedInvoiceId is { } pid) await Revisions.LoadAsync(pid);
    }

    /// <summary>Opens a stored posted invoice in this screen, read-only (edit button available), or straight into edit mode.</summary>
    public async Task OpenPostedAsync(Guid invoiceId, bool startEditing)
    {
        if (HasUnsavedWork) { Report(true, "في فاتورة شغالة لسه متحفظتش. احفظها أو امسحها الأول وبعدين افتح التعديل."); return; }
        PostedForEditData data;
        try { data = await gateway.LoadPostedForEditAsync(invoiceId); }
        catch (NotSupportedException) { Report(true, "تعديل الفاتورة مش متاح في الإصدار ده."); return; }
        catch (DomainException ex) { Report(true, Returns.ReturnsText.Arabic(ex.Message)); return; }
        await ApplyPostedAsync(data);
        await RefreshEditEligibilityAsync();
        if (startEditing) await BeginEditAsync();
    }

    private async Task ApplyPostedAsync(PostedForEditData d)
    {
        NewInvoice();
        IsEditingPosted = false;
        Warehouse.Restore(d.Detail.WarehouseId);
        Date = d.Detail.Date; if (d.Detail.Time is { } t) TimeText = Alabed.Presentation.Core.Common.AppFormat.Time(t);
        CustomerId = d.Detail.CustomerId; pickedCustomerName = d.Detail.CustomerName; OnPropertyChanged(nameof(CustomerName));
        if (d.Detail.InvoiceDiscountAmountPiastres > 0) { DiscountMode = InvoiceDiscountMode.Amount; InvoiceDiscountPiastres = d.Detail.InvoiceDiscountAmountPiastres; }
        else if (d.Detail.InvoiceDiscountPercentHundredths > 0) { DiscountMode = InvoiceDiscountMode.Percent; InvoiceDiscountPercentHundredths = d.Detail.InvoiceDiscountPercentHundredths; }
        for (var i = 0; i < d.Detail.Lines.Count; i++)
        {
            var l = d.Detail.Lines[i];
            var units = await search.UnitsOfProductAsync(l.ProductId);
            var hit = units.FirstOrDefault(u => u.ProductUnitId == l.ProductUnitId) ?? new ProductHit(l.ProductId, l.ProductUnitId, l.ProductName, "");
            Lines.Add(new SalesLineViewModel(hit, units.Count > 0 ? units : [hit], l.Quantity, l.Price) { DiscountPercentHundredths = l.DiscountPercentHundredths, LineId = d.LineIds[i] });
        }
        PostedNumber = d.Number; postedInvoiceId = d.Id; Warehouse.IsLocked = true;
        ReceivedText = ScaledNumber.FormatPlain(d.Paid.Piastres, 2, true);
        editBase = d; editBaseSignature = Signature(); editBaseLines = Snapshots();
        EditRefusalText = ""; EditReason = ""; IsEditReasonOpen = false;
        OnPropertyChanged(nameof(CanShowEditButton));
        try { lastPrintModel = await gateway.BuildPostedPrintModelAsync(d.Id); } catch (DomainException) { lastPrintModel = null; }
    }

    private IReadOnlyList<LineSnapshot> Snapshots() => Lines.Select((l, i) => new LineSnapshot(l.LineId?.ToString() ?? $"new-{i}", l.Name, l.UnitName, l.Quantity.ToUnits(), l.Price.Piastres, l.DiscountPercentHundredths / 100m, l.LineTotal.Piastres)).ToList();

    [RelayCommand]
    public async Task BeginEditAsync()
    {
        if (postedInvoiceId is not { } id || IsEditingPosted) return;
        PostedForEditData d;
        try { d = await gateway.LoadPostedForEditAsync(id); }
        catch (DomainException ex) { Report(true, Returns.ReturnsText.Arabic(ex.Message)); return; }
        if (!d.Eligibility.Allowed) { CanEditPosted = false; EditDisabledText = d.Eligibility.Message ?? ""; EditRefusalText = d.Eligibility.Message ?? "مينفعش تعدّل الفاتورة دي."; Report(true, EditRefusalText); return; }
        if (d.HasAmountLineDiscount) { EditRefusalText = "الفاتورة دي فيها خصم بمبلغ على صنف، والشاشة بتعدّل الخصم بالنسبة بس. مينفعش تتعدل من هنا."; Report(true, EditRefusalText); return; }
        await ApplyPostedAsync(d);
        IsEditingPosted = true; CanEditPosted = true;
        Report(false, "وضع التعديل. عدّل وبعدين اضغط احفظ التعديل واكتب السبب.");
    }

    /// <summary>Leaves edit mode and shows the stored invoice again; unsaved changes are dropped.</summary>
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
        var problems = Validate();
        if (problems.Count > 0) { Report(true, string.Join(" ", problems)); SoundRequested?.Invoke(SoundKind.Error); return; }
        if (Signature() == editBaseSignature) { Report(true, "مفيش أي تغيير عن الفاتورة المحفوظة."); return; }
        var header = new List<FieldChange>();
        if (editBase is { } b)
        {
            if (b.Detail.Date != Date) header.Add(new FieldChange("التاريخ", Alabed.Presentation.Core.Common.AppFormat.Date(b.Detail.Date), Alabed.Presentation.Core.Common.AppFormat.Date(Date)));
            if (b.Detail.CustomerId != CustomerId) header.Add(new FieldChange("العميل", b.Detail.CustomerName.Length == 0 ? "عميل نقدي" : b.Detail.CustomerName, CustomerName.Length == 0 ? "عميل نقدي" : CustomerName));
        }
        EditDiffSummary = RevisionDiffBuilder.Build(header, editBaseLines, Snapshots()).Summary + $". الإجمالي بعد التعديل: {Fmt.Money(Total)} ج.";
        IsEditReasonOpen = true;
    }

    [RelayCommand] private void CloseEditReason() { IsEditReasonOpen = false; }

    public EditPostedSalesInput BuildEditInput()
    {
        var b = editBase!;
        return new EditPostedSalesInput(Date, PickedTime, CustomerId ?? b.CashCustomerId, b.PriceListId, b.DueDate, b.Notes,
            Lines.Select(l => new EditPostedLineInput(l.LineId, l.Hit.ProductId, l.Hit.ProductUnitId, l.Quantity.ToUnits(), l.Price.ToPounds(),
                l.DiscountPercentHundredths > 0 ? DiscountKind.Percentage : DiscountKind.None, l.DiscountPercentHundredths / 100m)).ToList(),
            DiscountMode == InvoiceDiscountMode.Amount
                ? (InvoiceDiscountPiastres > 0 ? DiscountKind.Amount : DiscountKind.None)
                : (InvoiceDiscountPercentHundredths > 0 ? DiscountKind.Percentage : DiscountKind.None),
            DiscountMode == InvoiceDiscountMode.Amount ? InvoiceDiscountPiastres / 100m : InvoiceDiscountPercentHundredths / 100m);
    }

    [RelayCommand]
    public async Task ConfirmEditAsync()
    {
        if (!IsEditingPosted || postedInvoiceId is not { } id || editBase is null) return;
        var reason = EditReason.Trim();
        if (reason.Length == 0) { EditRefusalText = "لازم تكتب سبب التعديل."; return; }
        if (reason.Length > 500) { EditRefusalText = "سبب التعديل أطول من 500 حرف."; return; }
        IsSubmittingEdit = true; OnPropertyChanged(nameof(CanConfirmEdit)); EditRefusalText = "";
        try
        {
            var input = BuildEditInput();
            var outcome = await gateway.EditPostedAsync(id, input, reason, editBase.Revision);
            if (!outcome.Succeeded && outcome.Refusal?.Code == PostedEditRefusalCode.StaleRevision)
            {
                // someone saved a newer revision: reload through Load. Retry only when the stored invoice still looks like what we started from.
                var fresh = await gateway.LoadPostedForEditAsync(id);
                var mine = Signature();
                var keep = EditReason;
                var wasSame = fresh.Detail.Lines.Count == editBase.Detail.Lines.Count && fresh.Detail.Date == editBase.Detail.Date && fresh.Detail.CustomerId == editBase.Detail.CustomerId
                    && fresh.Detail.Lines.Zip(editBase.Detail.Lines).All(p => p.First.ProductUnitId == p.Second.ProductUnitId && p.First.Quantity == p.Second.Quantity && p.First.Price == p.Second.Price && p.First.DiscountPercentHundredths == p.Second.DiscountPercentHundredths);
                if (wasSame && fresh.Eligibility.Allowed)
                {
                    editBase = fresh;
                    outcome = await gateway.EditPostedAsync(id, BuildEditInput(), reason, fresh.Revision);
                }
                else
                {
                    await ApplyPostedAsync(fresh); IsEditingPosted = fresh.Eligibility.Allowed; EditReason = keep;
                    await Revisions.LoadAsync(id);
                    EditRefusalText = "الفاتورة اتعدّلت من مكان تاني وانت بتعدّل. رجّعتها زي ما هي دلوقتي. راجع التغييرات واعمل التعديل تاني.";
                    Report(true, EditRefusalText); SoundRequested?.Invoke(SoundKind.Error); return;
                }
            }
            if (!outcome.Succeeded)
            {
                EditRefusalText = outcome.Refusal?.Message ?? "التعديل اترفض.";
                Report(true, EditRefusalText); SoundRequested?.Invoke(SoundKind.Error); return;
            }
            IsEditReasonOpen = false; EditReason = "";
            var warn = outcome.Warnings.Select(WarningText).ToList();
            await ReloadStoredAsync(id);
            Report(false, $"اتسجّل تعديل رقم {outcome.NewRevisionNo} على فاتورة {PostedNumber}." + (warn.Count > 0 ? " تنبيه: " + string.Join("، ", warn) : ""));
            SoundRequested?.Invoke(SoundKind.Success);
        }
        catch (DomainException ex) { EditRefusalText = Returns.ReturnsText.Arabic(ex.Message); Report(true, EditRefusalText); SoundRequested?.Invoke(SoundKind.Error); }
        finally { IsSubmittingEdit = false; OnPropertyChanged(nameof(CanConfirmEdit)); }
    }
}
