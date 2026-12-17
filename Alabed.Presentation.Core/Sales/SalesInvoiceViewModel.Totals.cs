using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Alabed.Domain.Common;

namespace Alabed.Presentation.Core.Sales;

public enum InvoiceDiscountMode { Percent, Amount }

/// <summary>Totals zone: invoice discount hidden behind a button (percentage or a fixed amount), customer balance, quick-add of a new customer.</summary>
public sealed partial class SalesInvoiceViewModel
{
    // ---- discount (per invoice), hidden until asked for ----
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsPercentMode), nameof(IsAmountMode), nameof(DiscountAmount), nameof(Total), nameof(DiscountAmountText), nameof(TotalText))] private InvoiceDiscountMode discountMode = InvoiceDiscountMode.Percent;
    [ObservableProperty] private bool isDiscountOpen;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DiscountAmount), nameof(Total), nameof(DiscountAmountText), nameof(TotalText), nameof(HasDiscount))] private long invoiceDiscountPiastres;
    public bool IsPercentMode => DiscountMode == InvoiceDiscountMode.Percent;
    public bool IsAmountMode => DiscountMode == InvoiceDiscountMode.Amount;
    public bool HasDiscount => DiscountAmount.Piastres > 0;

    partial void OnDiscountModeChanged(InvoiceDiscountMode value) { Recalc(); OnPropertyChanged(nameof(HasDiscount)); }
    partial void OnInvoiceDiscountPiastresChanged(long value) => Recalc();

    public string InvoiceDiscountAmountText
    {
        get => InvoiceDiscountPiastres == 0 ? "" : Alabed.Grid.ScaledNumber.FormatPlain(InvoiceDiscountPiastres, 2, true);
        set
        {
            if (string.IsNullOrWhiteSpace(value)) { InvoiceDiscountPiastres = 0; return; }
            if (Alabed.Grid.ScaledNumber.TryParse(value.Trim(), 2, out var p) && p >= 0) InvoiceDiscountPiastres = p;
            else { Report(true, "الخصم لازم يكون مبلغ زي 25 أو 25.50."); OnPropertyChanged(); }
        }
    }

    [RelayCommand] private void ToggleDiscount() { if (PostedNumber is null || IsEditingPosted) IsDiscountOpen = !IsDiscountOpen; }
    [RelayCommand] private void UseDiscountPercent() { DiscountMode = InvoiceDiscountMode.Percent; InvoiceDiscountPiastres = 0; OnPropertyChanged(nameof(InvoiceDiscountAmountText)); }
    [RelayCommand] private void UseDiscountAmount() { DiscountMode = InvoiceDiscountMode.Amount; InvoiceDiscountPercentHundredths = 0; OnPropertyChanged(nameof(InvoiceDiscountText)); }
    [RelayCommand] private void ClearDiscount() { ResetDiscount(); Report(false, "اتشال خصم الفاتورة."); }

    private void ResetDiscount()
    {
        DiscountMode = InvoiceDiscountMode.Percent; InvoiceDiscountPiastres = 0; InvoiceDiscountPercentHundredths = 0; IsDiscountOpen = false;
        OnPropertyChanged(nameof(InvoiceDiscountAmountText)); OnPropertyChanged(nameof(InvoiceDiscountText));
    }

    // ---- customer balance (what he owes us / what we owe him) ----
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasBalance))] private string balanceText = "";
    public bool HasBalance => BalanceText.Length > 0;
    private int balanceVersion;

    private async Task RefreshBalanceAsync()
    {
        var v = ++balanceVersion;
        if (CustomerId is not { } id) { BalanceText = ""; return; }
        try
        {
            var b = await gateway.GetCustomerBalanceAsync(id);
            if (v != balanceVersion) return;
            // clear debtor/creditor labels (39725774): مدين = he owes us, دائن = we owe him, with the plain-words helper in brackets
            BalanceText = b is not { } m ? ""
                : m.Piastres > 0 ? $"مدين: {Fmt.Money(m)} ج (عليه)"
                : m.Piastres < 0 ? $"دائن: {Fmt.Money(Money.FromPiastres(-m.Piastres))} ج (ليه عندنا)"
                : "متصفر";
        }
        catch (DomainException) { if (v == balanceVersion) BalanceText = ""; }
    }

    // ---- quick-add of a customer that is not found ----
    [ObservableProperty] private string newCustomerPhone = "";
    public bool CanQuickAddCustomer => IsPickingCustomer && parties is not null && CustomerSearch.Trim().Length > 0 && CustomerResults.Count == 0;

    [RelayCommand]
    public async Task AddCustomerFromSearchAsync()
    {
        if (!CanQuickAddCustomer) return;
        try
        {
            var row = await parties!.AddAsync(CustomerSearch.Trim(), PartyType.Customer, string.IsNullOrWhiteSpace(NewCustomerPhone) ? null : NewCustomerPhone.Trim(), null);
            NewCustomerPhone = "";
            PickCustomerCommand.Execute(row);
            Report(false, $"اتضاف العميل \"{row.Name}\" واتختار على الفاتورة.");
        }
        catch (DomainException ex) { Report(true, Returns.ReturnsText.Arabic(ex.Message)); }
    }
}
