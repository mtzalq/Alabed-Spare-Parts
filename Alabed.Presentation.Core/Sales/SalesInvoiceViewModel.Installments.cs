using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Alabed.Domain.Common;

namespace Alabed.Presentation.Core.Sales;

/// <summary>PAY-04: equal monthly installments; the last one takes the remainder so the sum is exactly the invoice total.</summary>
public static class InstallmentPlan
{
    public const int MaxCount = 24;

    public static IReadOnlyList<(DateOnly Due, Money Amount)> Split(Money total, int count, DateOnly firstDue, int stepMonths = 1)
    {
        if (count < 2 || count > MaxCount) throw new ArgumentOutOfRangeException(nameof(count));
        var each = total.Piastres / count;
        var list = new List<(DateOnly, Money)>();
        for (var i = 0; i < count; i++)
            list.Add((firstDue.AddMonths(i * stepMonths), Money.FromPiastres(i == count - 1 ? total.Piastres - each * (count - 1) : each)));
        return list;
    }
}

// "تقسيط" on a posted customer invoice: number of installments, first due date, monthly step, preview, plain confirm, replaces any schedule.
public sealed partial class SalesInvoiceViewModel
{
    public ObservableCollection<string> InstallmentPreview { get; } = new();
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasInstallmentOffer))] private bool installmentsAvailable;
    [ObservableProperty] private bool isInstallmentOpen;
    [ObservableProperty] private bool isConfirmingInstallments;
    [ObservableProperty] private string installmentCountText = "3";
    [ObservableProperty] private string firstDueText = "";
    [ObservableProperty] private string stepMonthsText = "1";
    [ObservableProperty] private string installmentMessage = "";
    private Money installmentTotal;
    private List<(DateOnly Due, Money Amount)>? plan;
    public bool HasInstallmentOffer => InstallmentsAvailable && PostedNumber is not null;

    private async Task RefreshInstallmentOfferAsync()
    {
        ResetInstallments();
        if (postedInvoiceId is not { } id) return;
        try
        {
            if (await gateway.GetInstallmentBasisAsync(id) is { } total && total.Piastres > 0)
            {
                installmentTotal = total; InstallmentsAvailable = true;
                FirstDueText = DateOnly.FromDateTime(LocalNow()).AddMonths(1).ToString(Alabed.Presentation.Core.Common.AppFormat.DatePattern, CultureInfo.InvariantCulture);
            }
        }
        catch (DomainException) { /* no installment button */ }
    }

    private void ResetInstallments()
    {
        InstallmentsAvailable = false; IsInstallmentOpen = false; IsConfirmingInstallments = false; InstallmentPreview.Clear(); InstallmentMessage = ""; plan = null;
    }

    [RelayCommand] private void OpenInstallments() { if (HasInstallmentOffer) { IsInstallmentOpen = true; IsConfirmingInstallments = false; InstallmentMessage = "اكتب عدد الأقساط وتاريخ أول قسط، وبعدين دوس \"اعرض الأقساط\"."; } }
    /// <summary>Esc: closes the topmost open popup or confirm, one per press. False when nothing is open.</summary>
    private bool CancelTopmost()
    {
        if (IsEditReasonOpen) { IsEditReasonOpen = false; return true; }
        if (VoidDialog is { } v) { v.CancelCommand.Execute(null); return true; }
        if (QuickAdd is { } q) { q.CancelCommand.Execute(null); return true; }
        if (IsConfirmingOpenDraft) { CancelOpenDraft(); return true; }
        if (IsConfirmingDeleteDraft) { IsConfirmingDeleteDraft = false; return true; }
        if (IsDraftListOpen) { IsDraftListOpen = false; return true; }
        if (IsConfirmingInstallments) { IsConfirmingInstallments = false; return true; }
        if (IsInstallmentOpen) { CloseInstallments(); return true; }
        if (IsConfirmingCredit) { IsConfirmingCredit = false; return true; }
        if (IsPickingCustomer) { IsPickingCustomer = false; return true; }
        return false;
    }

    [RelayCommand] private void CloseInstallments() { IsInstallmentOpen = false; IsConfirmingInstallments = false; InstallmentPreview.Clear(); plan = null; }

    [RelayCommand]
    private void PreviewInstallments()
    {
        IsConfirmingInstallments = false; InstallmentPreview.Clear(); plan = null;
        if (!int.TryParse(ArabicNormalizer.Normalize(InstallmentCountText), NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count < 2 || count > InstallmentPlan.MaxCount)
        { InstallmentMessage = $"عدد الأقساط لازم يكون من 2 لـ {InstallmentPlan.MaxCount}."; return; }
        if (!int.TryParse(ArabicNormalizer.Normalize(StepMonthsText), NumberStyles.None, CultureInfo.InvariantCulture, out var step) || step < 1 || step > 12)
        { InstallmentMessage = "المدة بين الأقساط بالشهور، من 1 لـ 12."; return; }
        if (!Alabed.Grid.InputText.TryParseDate(ArabicNormalizer.Normalize(FirstDueText), out var first))
        { InstallmentMessage = "تاريخ أول قسط لازم يكون بالشكل يوم/شهر/سنة، مثلا 27/12/2026."; return; }
        plan = InstallmentPlan.Split(installmentTotal, count, first, step).ToList();
        for (var i = 0; i < plan.Count; i++) InstallmentPreview.Add($"القسط {i + 1}: {plan[i].Due.ToString(Alabed.Presentation.Core.Common.AppFormat.DatePattern, CultureInfo.InvariantCulture)}  ·  {Fmt.Money(plan[i].Amount)} ج");
        InstallmentMessage = $"إجمالي الأقساط {Fmt.Money(installmentTotal)} ج، كل {(step == 1 ? "شهر" : step + " شهور")} قسط، وآخر قسط فيه الباقي. لو راجعتها دوس \"اعتمد التقسيط\".";
    }

    [RelayCommand]
    private void AskInstallments()
    {
        if (plan is null) { InstallmentMessage = "دوس \"اعرض الأقساط\" الأول عشان تشوفها."; return; }
        IsConfirmingInstallments = true;
        InstallmentMessage = $"هتتسجل {plan.Count} أقساط على فاتورة {PostedNumber}، وأي جدول أقساط قديم عليها هيتمسح. تكمّل؟";
    }

    [RelayCommand]
    private async Task ConfirmInstallmentsAsync()
    {
        if (!IsConfirmingInstallments || plan is null || postedInvoiceId is not { } id) return;
        IsConfirmingInstallments = false;
        try
        {
            await gateway.SetInstallmentsAsync(id, plan);
            Report(false, $"اتسجّل {plan.Count} أقساط على فاتورة {PostedNumber}. هتلاقيها في تقرير \"الأقساط المستحقة\".");
            SoundRequested?.Invoke(SoundKind.Success);
            InstallmentPreview.Clear(); plan = null; IsInstallmentOpen = false; InstallmentMessage = "";
        }
        catch (DomainException ex) { InstallmentMessage = Returns.ReturnsText.Arabic(ex.Message); SoundRequested?.Invoke(SoundKind.Error); }
    }
}
