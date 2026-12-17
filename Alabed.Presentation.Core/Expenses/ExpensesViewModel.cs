using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Alabed.Domain.Common;
using Alabed.Grid;
using Alabed.Presentation.Core.Returns;
using Alabed.Presentation.Core.Sales;

namespace Alabed.Presentation.Core.Expenses;

public sealed record CategoryOption(Guid Id, string Name);

public sealed record ExpenseRow(Guid Id, string Number, DateOnly Date, string Category, Money Amount, string Method, string? Notes, bool IsVoided, string? VoidReason)
{
    public string DateText => Date.ToString(Alabed.Presentation.Core.Common.AppFormat.DatePattern, CultureInfo.InvariantCulture);
    public string AmountText => Fmt.Money(Amount);
    public string StatusText => IsVoided ? "ملغي: " + VoidReason : "";
}

public interface IExpensesGateway
{
    Task<IReadOnlyList<CategoryOption>> CategoriesAsync(CancellationToken ct = default);
    Task<Guid> AddCategoryAsync(string name, CancellationToken ct = default);
    Task<IReadOnlyList<PaymentMethodOption>> PaymentMethodsAsync(CancellationToken ct = default);
    /// <summary>Records and posts the voucher at once. Returns the voucher number.</summary>
    Task<string> RecordAsync(DateOnly date, Guid categoryId, decimal amountPounds, Guid paymentMethodId, string? notes, CancellationToken ct = default);
    Task VoidAsync(Guid expenseId, string reason, CancellationToken ct = default);
    Task<IReadOnlyList<ExpenseRow>> ListAsync(DateOnly? from, DateOnly? to, bool includeVoided, CancellationToken ct = default);
}

/// <summary>Expense vouchers (EXP-01/02/04): pick a category, amount, payment method; recorded and deducted at once. Void keeps the voucher and its reason.</summary>
public sealed partial class ExpensesViewModel(IExpensesGateway gateway, Func<DateTime>? clock = null) : ObservableObject
{
    private readonly Func<DateTime> now = clock ?? (() => DateTime.Now);

    public ObservableCollection<CategoryOption> Categories { get; } = new();
    public ObservableCollection<PaymentMethodOption> PaymentMethods { get; } = new();
    public ObservableCollection<ExpenseRow> Rows { get; } = new();

    [ObservableProperty] private CategoryOption? selectedCategory;
    [ObservableProperty] private PaymentMethodOption? selectedPaymentMethod;
    [ObservableProperty] private string dateText = "";
    [ObservableProperty] private string amountText = "";
    [ObservableProperty] private string notes = "";
    [ObservableProperty] private string newCategoryName = "";
    [ObservableProperty] private bool showAllMonths;
    [ObservableProperty] private bool showVoided;
    [ObservableProperty] private ExpenseRow? selectedRow;
    [ObservableProperty] private string voidReason = "";
    [ObservableProperty] private string totalText = "0.00";
    [ObservableProperty] private string message = "";
    [ObservableProperty] private bool isError;

    private void Report(bool error, string text) { IsError = error; Message = text; }

    partial void OnShowAllMonthsChanged(bool value) => _ = RefreshAsync();
    partial void OnShowVoidedChanged(bool value) => _ = RefreshAsync();

    [RelayCommand]
    public async Task LoadAsync()
    {
        DateText = Format(DateOnly.FromDateTime(now()));
        Categories.Clear(); foreach (var c in await gateway.CategoriesAsync()) Categories.Add(c);
        PaymentMethods.Clear(); foreach (var m in await gateway.PaymentMethodsAsync()) PaymentMethods.Add(m);
        SelectedCategory ??= Categories.FirstOrDefault(); 
        if (SelectedPaymentMethod is null) { var cash = PaymentMethods.Where(m => m.IsCash).ToList(); SelectedPaymentMethod = cash.Count == 1 ? cash[0] : null; }   // only the single cash method; never first-in-list
        await RefreshAsync();
    }

    private static string Format(DateOnly d) => d.ToString(Alabed.Presentation.Core.Common.AppFormat.DatePattern, CultureInfo.InvariantCulture);

    internal static bool TryParseDate(string? text, out DateOnly date)
        => Alabed.Grid.InputText.TryParseDate(text?.Trim(), out date);

    public async Task RefreshAsync()
    {
        var today = DateOnly.FromDateTime(now());
        DateOnly? from = ShowAllMonths ? null : new DateOnly(today.Year, today.Month, 1);
        Rows.Clear();
        foreach (var r in await gateway.ListAsync(from, null, ShowVoided)) Rows.Add(r);
        TotalText = Fmt.Money(Money.FromPiastres(Rows.Where(r => !r.IsVoided).Sum(r => r.Amount.Piastres)));
    }

    [RelayCommand]
    public async Task AddCategoryAsync()
    {
        if (string.IsNullOrWhiteSpace(NewCategoryName)) { Report(true, "اكتب اسم البند الأول (مثلا: إيجار، كهرباء، نقل)."); return; }
        try
        {
            var id = await gateway.AddCategoryAsync(NewCategoryName);
            Categories.Clear(); foreach (var c in await gateway.CategoriesAsync()) Categories.Add(c);
            SelectedCategory = Categories.FirstOrDefault(c => c.Id == id);
            Report(false, $"البند \"{SelectedCategory?.Name}\" جاهز."); NewCategoryName = "";
        }
        catch (DomainException ex) { Report(true, ReturnsText.Arabic(ex.Message)); }
    }

    [RelayCommand]
    public async Task RecordAsync()
    {
        var problems = new List<string>();
        if (SelectedCategory is null) problems.Add("اختار بند المصروف.");
        if (!TryParseDate(DateText, out var date)) problems.Add("التاريخ لازم يكون بالشكل يوم/شهر/سنة، مثلا 27/11/2026.");
        if (!ScaledNumber.TryParse(AmountText?.Trim(), 2, out var piastres) || piastres <= 0) problems.Add("اكتب مبلغ أكبر من صفر.");
        if (SelectedPaymentMethod is null) problems.Add("اختار الخزينة أو طريقة الدفع.");
        if (problems.Count > 0) { Report(true, string.Join(" ", problems)); return; }
        try
        {
            var number = await gateway.RecordAsync(date, SelectedCategory!.Id, piastres / 100m, SelectedPaymentMethod!.Id, string.IsNullOrWhiteSpace(Notes) ? null : Notes.Trim());
            Report(false, $"اتسجل سند مصروف رقم {number} بقيمة {Fmt.Money(Money.FromPiastres(piastres))} ج.");
            AmountText = ""; Notes = "";
            await RefreshAsync();
        }
        catch (DomainException ex) { Report(true, ReturnsText.Arabic(ex.Message)); }
    }

    [RelayCommand]
    public async Task VoidAsync()
    {
        if (SelectedRow is not { } row) { Report(true, "اختار السند اللي عايز تلغيه من القائمة."); return; }
        if (row.IsVoided) { Report(true, "السند ده ملغي قبل كده."); return; }
        if (string.IsNullOrWhiteSpace(VoidReason)) { Report(true, "اكتب سبب الإلغاء. السند هيفضل ظاهر ومعاه السبب."); return; }
        try
        {
            await gateway.VoidAsync(row.Id, VoidReason.Trim());
            Report(false, $"اتلغى سند المصروف رقم {row.Number}.");
            VoidReason = ""; await RefreshAsync();
        }
        catch (DomainException ex) { Report(true, ReturnsText.Arabic(ex.Message)); }
    }
}
