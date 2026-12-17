using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Alabed.Domain.Common;
using Alabed.Grid;

namespace Alabed.Presentation.Core.Sales;

/// <summary>Port for the failed-scan / F6 quick add (T-SAL-34a). Creates the item with one base unit and a default selling price.</summary>
public interface IQuickAddGateway
{
    Task<ProductHit> CreateAsync(string name, string? barcode, Money price, CancellationToken ct = default);
}

/// <summary>Quick add: name + selling price, barcode prefilled when it came from a failed scan. Everything else is filled in later.</summary>
public partial class QuickAddViewModel(IQuickAddGateway gateway, string? barcode) : ObservableObject
{
    public string? Barcode { get; } = barcode;
    public bool HasBarcode => !string.IsNullOrWhiteSpace(Barcode);

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanSave)), NotifyCanExecuteChangedFor(nameof(SaveCommand))] private string name = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanSave)), NotifyCanExecuteChangedFor(nameof(SaveCommand))] private string priceText = "";
    [ObservableProperty] private string message = "";
    [ObservableProperty] private bool isError;

    public event Action<ProductHit>? Saved;
    public event Action? Cancelled;

    private bool TryPrice(out Money m)
    {
        m = default;
        if (!ScaledNumber.TryParse(PriceText?.Trim(), 2, out var p) || p <= 0) return false;
        m = Money.FromPiastres(p); return true;
    }

    public bool CanSave => !string.IsNullOrWhiteSpace(Name) && TryPrice(out _);

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        if (!TryPrice(out var price)) return;
        try
        {
            var hit = await gateway.CreateAsync(Name.Trim(), HasBarcode ? Barcode!.Trim() : null, price);
            Saved?.Invoke(hit);
        }
        catch (DomainException ex) { IsError = true; Message = Returns.ReturnsText.Arabic(ex.Message); }
    }

    [RelayCommand] private void Cancel() => Cancelled?.Invoke();
}

/// <summary>F11 void dialog (PO-20/21): a written reason is mandatory; confirm stays disabled until one is typed.</summary>
public partial class VoidDialogViewModel(string invoiceNumber, Func<string, Task> confirm, bool hasPayments = false) : ObservableObject
{
    public string InvoiceNumber { get; } = invoiceNumber;
    /// <summary>Stage 9 (D1): the invoice has money allocated to it, so voiding only reverses that allocation.</summary>
    public bool HasPayments { get; } = hasPayments;
    /// <summary>What the confirm button says. With payments it must name what happens to the money.</summary>
    public string ConfirmText => HasPayments ? "الغي الفاتورة وارجّع تخصيصها بس" : "تأكيد الإلغاء";
    /// <summary>The line above the reason box: with payments, the cashier must know the voucher stays posted.</summary>
    public string PaymentsNote => HasPayments
        ? "الفاتورة عليها مدفوعات. الإلغاء هيرجّع الجزء اللي متخصّص للفاتورة دي بس، والسند هيفضل مسجّل زي ما هو، والباقي منه هيفضل رصيد للعميل."
        : "";
    public bool ShowPaymentsNote => HasPayments;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanConfirm)), NotifyCanExecuteChangedFor(nameof(ConfirmCommand))] private string reason = "";
    [ObservableProperty] private string message = "";
    [ObservableProperty] private bool isError;
    public bool CanConfirm => !string.IsNullOrWhiteSpace(Reason);
    /// <summary>C2: the plain void refused because money is allocated; only then does the second path appear.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanConfirmWithPayments))] private bool canVoidWithPayments;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanConfirmWithPayments))] private bool voidWithPayments;
    public Func<string, Task>? ConfirmWithPayments { get; init; }
    public bool CanConfirmWithPayments => CanVoidWithPayments && VoidWithPayments;
    public event Action? Closed;

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private async Task ConfirmAsync()
    {
        try
        {
            if (VoidWithPayments && ConfirmWithPayments is not null) await ConfirmWithPayments(Reason.Trim());
            else await confirm(Reason.Trim());
            Closed?.Invoke();
        }
        catch (DomainException ex) { IsError = true; Message = Returns.ReturnsText.Arabic(ex.Message); }
    }

    [RelayCommand] private void Cancel() => Closed?.Invoke();
}
