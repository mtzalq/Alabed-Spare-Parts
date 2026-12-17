using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Alabed.Domain.Common;
using Alabed.Grid;

namespace Alabed.Presentation.Core.Dashboard;

/// <summary>One bar of the "last periods" strip. Height is already normalized for the view (6..54 px).</summary>
public sealed record ProfitBar(string Label, double Height, string Tooltip, bool IsCurrent, bool IsNegative);

/// <summary>
/// The profit card on the home screen: a date range (or one of four shortcuts), the four figures behind
/// the net profit, and the change against the previous range of the same length.
/// Every number comes from <see cref="IProfitCardGateway"/>; the card never invents a figure.
/// </summary>
public sealed partial class ProfitCardViewModel : ObservableObject
{
    public const string DefaultVariant = "A";
    /// <summary>Design switch while the owner picks between the two card variants (A hero, B split).</summary>
    public const string VariantVariable = "ALABED_PROFIT_CARD_VARIANT";

    private static readonly string[] MonthNames =
        ["يناير", "فبراير", "مارس", "أبريل", "مايو", "يونيو", "يوليو", "أغسطس", "سبتمبر", "أكتوبر", "نوفمبر", "ديسمبر"];

    private readonly IProfitCardGateway gateway;
    private readonly Func<DateTime> now;
    private bool suppressRangeEdit;
    private int generation;

    public ProfitCardViewModel(IProfitCardGateway gateway, Func<DateTime>? clock = null, string? variant = null)
    {
        this.gateway = gateway;
        now = clock ?? (() => DateTime.Now);
        var v = variant ?? Environment.GetEnvironmentVariable(VariantVariable);
        Variant = string.Equals(v, "B", StringComparison.OrdinalIgnoreCase) ? "B" : DefaultVariant;
    }

    public string Variant { get; }
    public ObservableCollection<ProfitBar> Bars { get; } = new();

    [ObservableProperty] private DateTime? fromDate;
    [ObservableProperty] private DateTime? toDate;
    [ObservableProperty] private ProfitPeriodPreset? activePreset;

    [ObservableProperty] private string netProfitText = "0";
    [ObservableProperty] private string salesText = "0";
    [ObservableProperty] private string costText = "0";
    [ObservableProperty] private string expensesText = "0";
    [ObservableProperty] private string returnsText = "0";
    [ObservableProperty] private bool hasReturns;
    [ObservableProperty] private string periodLabel = "";

    [ObservableProperty] private bool hasDelta;
    [ObservableProperty] private bool deltaUp;
    [ObservableProperty] private string deltaText = "";
    [ObservableProperty] private string deltaNote = "مقارنة بالفترة السابقة";
    /// <summary>Shown as its own line when there is nothing to compare against (never inside the number row).</summary>
    [ObservableProperty] private string previousNote = "";
    [ObservableProperty] private bool hasPreviousNote;
    [ObservableProperty] private string previousNetText = "";

    [ObservableProperty] private bool isLoading;
    [ObservableProperty] private bool isEmpty;
    [ObservableProperty] private bool hasError;
    [ObservableProperty] private string errorText = "";

    [ObservableProperty] private bool hasUnknownCost;
    [ObservableProperty] private int unknownCostCount;
    [ObservableProperty] private string unknownCostText = "";

    [ObservableProperty] private bool hasWarning;
    [ObservableProperty] private string warningText = "";

    [ObservableProperty] private bool hasBars;
    [ObservableProperty] private string barsCaption = "";

    /// <summary>Each figure as a share of sales (0..1), for the statement-style variant's bars.</summary>
    [ObservableProperty] private double returnsShare;
    [ObservableProperty] private double costShare;
    [ObservableProperty] private double expensesShare;
    [ObservableProperty] private double netShare;

    public bool IsCurrentMonthActive => ActivePreset == ProfitPeriodPreset.CurrentMonth;
    public bool IsLastMonthActive => ActivePreset == ProfitPeriodPreset.LastMonth;
    public bool IsLast30DaysActive => ActivePreset == ProfitPeriodPreset.Last30Days;
    public bool IsThisYearActive => ActivePreset == ProfitPeriodPreset.ThisYear;

    partial void OnActivePresetChanged(ProfitPeriodPreset? value)
    {
        OnPropertyChanged(nameof(IsCurrentMonthActive));
        OnPropertyChanged(nameof(IsLastMonthActive));
        OnPropertyChanged(nameof(IsLast30DaysActive));
        OnPropertyChanged(nameof(IsThisYearActive));
    }

    partial void OnFromDateChanged(DateTime? value) => RangeEdited();
    partial void OnToDateChanged(DateTime? value) => RangeEdited();

    private void RangeEdited()
    {
        if (suppressRangeEdit) return;
        ActivePreset = null;
        if (FromDate is not null && ToDate is not null) _ = RefreshAsync();
    }

    /// <summary>Money as the owner asked: Latin digits, thousands separators, no empty decimals (48,750 / 48,750.35).</summary>
    public static string MoneyText(Money m) => ScaledNumber.Format(m.Piastres, 2, true);

    public static string ArabicDate(DateOnly d) => $"{d.Day} {MonthNames[d.Month - 1]} {d.Year}";

    public static string PeriodText(DateOnly from, DateOnly to) =>
        from == to ? ArabicDate(from) : $"{ArabicDate(from)} إلى {ArabicDate(to)}";

    public static (DateOnly From, DateOnly To) RangeFor(ProfitPeriodPreset preset, DateOnly today)
    {
        var firstOfMonth = new DateOnly(today.Year, today.Month, 1);
        return preset switch
        {
            ProfitPeriodPreset.CurrentMonth => (firstOfMonth, today),
            ProfitPeriodPreset.LastMonth => (firstOfMonth.AddMonths(-1), firstOfMonth.AddDays(-1)),
            ProfitPeriodPreset.Last30Days => (today.AddDays(-29), today),
            ProfitPeriodPreset.ThisYear => (new DateOnly(today.Year, 1, 1), today),
            _ => (today, today),
        };
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        if (FromDate is null || ToDate is null) await ApplyPresetAsync(ProfitPeriodPreset.CurrentMonth);
        else await RefreshAsync();
    }

    [RelayCommand] private Task CurrentMonthAsync() => ApplyPresetAsync(ProfitPeriodPreset.CurrentMonth);
    [RelayCommand] private Task LastMonthAsync() => ApplyPresetAsync(ProfitPeriodPreset.LastMonth);
    [RelayCommand] private Task Last30DaysAsync() => ApplyPresetAsync(ProfitPeriodPreset.Last30Days);
    [RelayCommand] private Task ThisYearAsync() => ApplyPresetAsync(ProfitPeriodPreset.ThisYear);

    public async Task ApplyPresetAsync(ProfitPeriodPreset preset)
    {
        var (from, to) = RangeFor(preset, DateOnly.FromDateTime(now()));
        suppressRangeEdit = true;
        FromDate = from.ToDateTime(TimeOnly.MinValue);
        ToDate = to.ToDateTime(TimeOnly.MinValue);
        ActivePreset = preset;
        suppressRangeEdit = false;
        await RefreshAsync();
    }

    /// <summary>Reads the range currently in the two dates and rebuilds the card. A newer call always wins.</summary>
    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (FromDate is null || ToDate is null)
        {
            HasError = true; ErrorText = "اختار تاريخ البداية وتاريخ النهاية."; IsLoading = false;
            return;
        }
        var from = DateOnly.FromDateTime(FromDate.Value);
        var to = DateOnly.FromDateTime(ToDate.Value);
        if (to < from) (from, to) = (to, from);

        var gen = ++generation;
        IsLoading = true; HasError = false; ErrorText = "";
        try
        {
            var data = await gateway.GetAsync(from, to);
            if (gen != generation) return;
            Apply(data);
        }
        catch (Exception)
        {
            if (gen != generation) return;
            HasError = true;
            ErrorText = "مش قادر أجيب أرقام الربح دلوقتي. جرّب تاني.";
            IsEmpty = false; HasDelta = false; HasBars = false;
            Bars.Clear();
        }
        finally
        {
            if (gen == generation) IsLoading = false;
        }
    }

    private void Apply(ProfitCardData d)
    {
        PeriodLabel = PeriodText(d.From, d.To);
        var c = d.Current;
        IsEmpty = c.IsEmpty;
        NetProfitText = MoneyText(c.Net);
        SalesText = MoneyText(c.Sales);
        CostText = MoneyText(c.CostOfGoodsSold);
        ExpensesText = MoneyText(c.Expenses);
        ReturnsText = MoneyText(c.Returns);
        HasReturns = c.Returns.Piastres != 0;

        double Share(Money m) => Math.Clamp(Math.Abs(m.Piastres) / (double)Math.Max(1L, Math.Abs(c.Sales.Piastres)), 0, 1);
        ReturnsShare = Share(c.Returns);
        CostShare = Share(c.CostOfGoodsSold);
        ExpensesShare = Share(c.Expenses);
        NetShare = Share(c.Net);

        UnknownCostCount = d.UnknownCostItemCount;
        HasUnknownCost = d.UnknownCostItemCount > 0;
        UnknownCostText = d.UnknownCostItemCount switch
        {
            0 => "",
            1 => "صنف واحد بتكلفته مش مسجلة. الصنف ده مش محسوب في الربح.",
            2 => "صنفين تكلفتهم مش مسجلة. الأصناف دي مش محسوبة في الربح.",
            _ => $"{d.UnknownCostItemCount} صنف بتكلفتهم مش مسجلة. الأصناف دي مش محسوبة في الربح.",
        };

        HasWarning = d.ApproximateDateRows > 0;
        WarningText = HasWarning
            ? $"في {d.ApproximateDateRows} حركة بتاريخ تقريبي، فالأرقام دي على أساس تقريبي."
            : "";

        var previous = d.Previous;
        PreviousNetText = MoneyText(previous.Net);
        PreviousNote = "";
        HasPreviousNote = false;
        if (c.IsEmpty)
        {
            HasDelta = false;
            DeltaText = "";
            DeltaNote = "";
        }
        else if (previous.IsEmpty || previous.Net.Piastres == 0)
        {
            HasDelta = false;
            DeltaText = "";
            DeltaNote = "";
            PreviousNote = "مفيش حركة في الفترة اللي قبلها نقارن بيها.";
            HasPreviousNote = true;
        }
        else
        {
            var pct = (c.Net.Piastres - previous.Net.Piastres) * 100.0 / Math.Abs((double)previous.Net.Piastres);
            DeltaUp = pct >= 0;
            DeltaText = (pct >= 0 ? "+" : "") + pct.ToString("0.0", CultureInfo.InvariantCulture) + "%";
            DeltaNote = "مقارنة بالفترة السابقة";
            HasDelta = true;
        }

        Bars.Clear();
        var points = d.History ?? [];
        long max = 0;
        foreach (var p in points) max = Math.Max(max, Math.Abs(p.NetProfit.Piastres));
        foreach (var p in points)
            Bars.Add(new ProfitBar(
                PeriodText(p.From, p.To),
                max == 0 ? 8 : 8 + 46.0 * Math.Abs(p.NetProfit.Piastres) / max,
                $"{PeriodText(p.From, p.To)}: {MoneyText(p.NetProfit)} ج",
                p.To == d.To,
                p.NetProfit.Piastres < 0));
        HasBars = Bars.Count > 0;
        BarsCaption = points.Count == 0 ? "" : $"آخر {points.Count} فترات";
    }
}
