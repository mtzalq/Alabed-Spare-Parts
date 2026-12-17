using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Alabed.Presentation.Core.Settings;

public sealed record PaymentMethodRow(Guid Id, string Name, bool IsCash, bool IsActive)
{
    /// <summary>Grid display only: a blank cash column reads better than "False".</summary>
    public string CashText => IsCash ? "نقدية" : "";
    public string StatusText => IsActive ? "شغالة" : "موقوفة";
}

public interface IPaymentMethodsGateway
{
    Task<IReadOnlyList<PaymentMethodRow>> ListAsync(CancellationToken ct = default);
    Task<Guid> AddAsync(string name, bool isCash, CancellationToken ct = default);
    /// <summary>إيقاف/تشغيل. الإيقاف بيخفّيها من قوايم الاختيار وبيعمل سندات قديمة زي ما هي. مفيش حذف.</summary>
    Task SetActiveAsync(Guid id, bool active, CancellationToken ct = default);
}

/// <summary>طرق الدفع: إضافة، وإيقاف/تشغيل. الإيقاف مش حذف.</summary>
public sealed partial class PaymentMethodsViewModel(IPaymentMethodsGateway gateway) : ObservableObject
{
    public ObservableCollection<PaymentMethodRow> Rows { get; } = new();
    [ObservableProperty] private string newName = "";
    [ObservableProperty] private bool newIsCash = true;
    [ObservableProperty] private PaymentMethodRow? selectedRow;
    [ObservableProperty] private string message = "";
    [ObservableProperty] private bool isError;

    private void Report(bool error, string text) { IsError = error; Message = text; }

    [RelayCommand]
    public async Task LoadAsync()
    {
        Rows.Clear();
        foreach (var r in await gateway.ListAsync()) Rows.Add(r);
    }

    [RelayCommand]
    public async Task AddAsync()
    {
        if (string.IsNullOrWhiteSpace(NewName)) { Report(true, "اكتب اسم طريقة الدفع الأول."); return; }
        await gateway.AddAsync(NewName.Trim(), NewIsCash);
        NewName = ""; Report(false, "اتضافت."); await LoadAsync();
    }

    [RelayCommand]
    public async Task ToggleActiveAsync()
    {
        if (SelectedRow is not { } row) { Report(true, "اختار طريقة دفع من القايمة الأول."); return; }
        try
        {
            await gateway.SetActiveAsync(row.Id, !row.IsActive);
            Report(false, row.IsActive ? "اتوقفت: مش هتظهر في السندات الجديدة، وسنداتها القديمة زي ما هي."
                                       : "اتشغّلت: هتظهر في السندات الجديدة.");
            await LoadAsync();
        }
        catch (Exception ex) { Report(true, ex.Message); }   // رسالة المنع بتيجي من الخدمة بالعربي
    }
}
