using Alabed.Domain.Common;
using Alabed.Presentation.Core.Dashboard;
using Shouldly;
using Xunit;

/// <summary>The profit card's own logic: the four shortcuts, the equation, the delta, and its four states.</summary>
public class ProfitCardTests
{
    private static readonly DateTime Now = new(2026, 12, 9, 10, 30, 0);

    private sealed class FakeGateway : IProfitCardGateway
    {
        public readonly List<(DateOnly From, DateOnly To)> Calls = new();
        public Func<DateOnly, DateOnly, ProfitCardData> Build = (f, t) => new(f, t, ProfitFigures.Empty, ProfitFigures.Empty);
        public Exception? Fail;
        public TaskCompletionSource? Gate;

        public async Task<ProfitCardData> GetAsync(DateOnly from, DateOnly to, CancellationToken ct = default)
        {
            Calls.Add((from, to));
            var build = Build;
            if (Gate is not null) await Gate.Task;
            if (Fail is not null) throw Fail;
            return build(from, to);
        }
    }

    private static ProfitFigures F(long sales, long returns, long cogs, long expenses) =>
        new(Money.FromPiastres(sales), Money.FromPiastres(returns), Money.FromPiastres(cogs), Money.FromPiastres(expenses));

    private static void NoArabicIndicDigits(string text) =>
        text.Any(c => c is >= '\u0660' and <= '\u0669').ShouldBeFalse($"'{text}' must use English digits");

    [Fact]
    public async Task Current_month_shortcut_runs_from_the_first_of_the_month_to_today()
    {
        var g = new FakeGateway();
        var vm = new ProfitCardViewModel(g, () => Now);
        await vm.LoadAsync();

        g.Calls.ShouldHaveSingleItem().ShouldBe((new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 9)));
        vm.ActivePreset.ShouldBe(ProfitPeriodPreset.CurrentMonth);
        vm.IsCurrentMonthActive.ShouldBeTrue();
        vm.IsLastMonthActive.ShouldBeFalse();
        vm.PeriodLabel.ShouldBe("1 ديسمبر 2026 إلى 9 ديسمبر 2026");
    }

    [Fact]
    public async Task Last_month_shortcut_covers_the_whole_previous_month()
    {
        var g = new FakeGateway();
        var vm = new ProfitCardViewModel(g, () => Now);
        await vm.ApplyPresetAsync(ProfitPeriodPreset.LastMonth);

        g.Calls.Single().ShouldBe((new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30)));
        vm.IsLastMonthActive.ShouldBeTrue();
        vm.PeriodLabel.ShouldBe("1 نوفمبر 2026 إلى 30 نوفمبر 2026");
    }

    [Fact]
    public async Task Last_30_days_and_this_year_shortcuts()
    {
        var g = new FakeGateway();
        var vm = new ProfitCardViewModel(g, () => Now);

        await vm.ApplyPresetAsync(ProfitPeriodPreset.Last30Days);
        g.Calls[^1].ShouldBe((new DateOnly(2026, 11, 10), new DateOnly(2026, 12, 9)));
        vm.IsLast30DaysActive.ShouldBeTrue();

        await vm.ApplyPresetAsync(ProfitPeriodPreset.ThisYear);
        g.Calls[^1].ShouldBe((new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 9)));
        vm.IsThisYearActive.ShouldBeTrue();
        vm.IsLast30DaysActive.ShouldBeFalse();
    }

    [Fact]
    public async Task Net_is_sales_minus_returns_minus_cost_minus_expenses_in_english_digits()
    {
        var g = new FakeGateway
        {
            Build = (f, t) => new(f, t, F(31_240_000, 120_000, 24_165_000, 2_300_000), ProfitFigures.Empty),
        };
        var vm = new ProfitCardViewModel(g, () => Now);
        await vm.LoadAsync();

        vm.SalesText.ShouldBe("312,400");
        vm.ReturnsText.ShouldBe("1,200");
        vm.CostText.ShouldBe("241,650");
        vm.ExpensesText.ShouldBe("23,000");
        vm.NetProfitText.ShouldBe("46,550");   // 312,400 - 1,200 - 241,650 - 23,000
        vm.HasReturns.ShouldBeTrue();
        vm.IsEmpty.ShouldBeFalse();
        foreach (var t in new[] { vm.SalesText, vm.ReturnsText, vm.CostText, vm.ExpensesText, vm.NetProfitText })
            NoArabicIndicDigits(t);
    }

    [Fact]
    public async Task Keeps_the_piastres_when_the_amount_is_not_a_whole_pound()
    {
        var g = new FakeGateway { Build = (f, t) => new(f, t, F(100_035, 0, 0, 0), ProfitFigures.Empty) };
        var vm = new ProfitCardViewModel(g, () => Now);
        await vm.LoadAsync();

        vm.SalesText.ShouldBe("1,000.35");
        vm.HasReturns.ShouldBeFalse();
    }

    [Fact]
    public async Task Delta_is_the_change_against_the_previous_period_of_the_same_length()
    {
        // current net 1,100.00; previous net 400.00 -> +175.0%
        var g = new FakeGateway
        {
            Build = (f, t) => new(f, t, F(180_000, 0, 40_000, 30_000), F(90_000, 0, 50_000, 0)),
        };
        var vm = new ProfitCardViewModel(g, () => Now);
        await vm.LoadAsync();

        vm.HasDelta.ShouldBeTrue();
        vm.DeltaUp.ShouldBeTrue();
        vm.DeltaText.ShouldBe("+175.0%");
        vm.DeltaNote.ShouldBe("مقارنة بالفترة السابقة");
        NoArabicIndicDigits(vm.DeltaText);
    }

    [Fact]
    public async Task A_drop_shows_a_minus_and_is_not_an_up()
    {
        var g = new FakeGateway { Build = (f, t) => new(f, t, F(50_000, 0, 0, 0), F(100_000, 0, 0, 0)) };
        var vm = new ProfitCardViewModel(g, () => Now);
        await vm.LoadAsync();

        vm.DeltaText.ShouldBe("-50.0%");
        vm.DeltaUp.ShouldBeFalse();
    }

    [Fact]
    public async Task No_previous_data_means_no_percentage_instead_of_infinity()
    {
        var g = new FakeGateway { Build = (f, t) => new(f, t, F(50_000, 0, 0, 0), ProfitFigures.Empty) };
        var vm = new ProfitCardViewModel(g, () => Now);
        await vm.LoadAsync();

        vm.HasDelta.ShouldBeFalse();
        vm.DeltaText.ShouldBe("");
        vm.DeltaNote.ShouldBe("");
        vm.HasPreviousNote.ShouldBeTrue();
        vm.PreviousNote.ShouldContain("مفيش");
    }

    [Fact]
    public async Task An_empty_period_says_so_instead_of_showing_zeros()
    {
        var g = new FakeGateway { Build = (f, t) => new(f, t, ProfitFigures.Empty, ProfitFigures.Empty) };
        var vm = new ProfitCardViewModel(g, () => Now);
        await vm.LoadAsync();

        vm.IsEmpty.ShouldBeTrue();
        vm.NetProfitText.ShouldBe("0");
        vm.SalesText.ShouldBe("0");
        vm.HasDelta.ShouldBeFalse();
        vm.HasError.ShouldBeFalse();
        vm.IsLoading.ShouldBeFalse();
    }

    [Fact]
    public async Task Items_without_a_recorded_cost_are_flagged_and_counted()
    {
        var g = new FakeGateway
        {
            Build = (f, t) => new(f, t, F(50_000, 0, 0, 0), ProfitFigures.Empty, UnknownCostItemCount: 3),
        };
        var vm = new ProfitCardViewModel(g, () => Now);
        await vm.LoadAsync();

        vm.HasUnknownCost.ShouldBeTrue();
        vm.UnknownCostCount.ShouldBe(3);
        vm.UnknownCostText.ShouldStartWith("3 صنف");
        vm.UnknownCostText.ShouldContain("مش مسجلة");
        vm.UnknownCostText.ShouldContain("مش محسوبة في الربح");
    }

    [Fact]
    public async Task A_single_item_without_cost_reads_naturally()
    {
        var g = new FakeGateway
        {
            Build = (f, t) => new(f, t, F(50_000, 0, 0, 0), ProfitFigures.Empty, UnknownCostItemCount: 1),
        };
        var vm = new ProfitCardViewModel(g, () => Now);
        await vm.LoadAsync();

        vm.UnknownCostText.ShouldStartWith("صنف واحد");
        NoArabicIndicDigits(vm.UnknownCostText);
    }

    [Fact]
    public async Task A_failing_service_shows_the_error_state_and_retry_recovers()
    {
        var g = new FakeGateway { Fail = new InvalidOperationException("db down") };
        var vm = new ProfitCardViewModel(g, () => Now);
        await vm.LoadAsync();

        vm.HasError.ShouldBeTrue();
        vm.ErrorText.ShouldNotBeEmpty();
        vm.IsLoading.ShouldBeFalse();

        g.Fail = null;
        g.Build = (f, t) => new(f, t, F(10_000, 0, 0, 0), ProfitFigures.Empty);
        await vm.RefreshAsync();

        vm.HasError.ShouldBeFalse();
        vm.SalesText.ShouldBe("100");
    }

    [Fact]
    public async Task A_late_answer_never_overwrites_a_newer_one()
    {
        var g = new FakeGateway { Build = (f, t) => new(f, t, F(500_000, 0, 0, 0), ProfitFigures.Empty) };
        var vm = new ProfitCardViewModel(g, () => Now);
        await vm.LoadAsync();

        var gate = new TaskCompletionSource();
        g.Gate = gate;
        var slow = vm.RefreshAsync();

        g.Gate = null;
        g.Build = (f, t) => new(f, t, F(100_000, 0, 0, 0), ProfitFigures.Empty);
        await vm.RefreshAsync();

        gate.SetResult();
        await slow;

        vm.SalesText.ShouldBe("1,000");
    }

    [Fact]
    public async Task The_strip_holds_the_last_six_periods_with_the_current_one_marked()
    {
        var history = new List<ProfitHistoryPoint>();
        for (var i = 5; i >= 0; i--)
            history.Add(new(new DateOnly(2026, 12, 1).AddDays(-i * 9), new DateOnly(2026, 12, 9).AddDays(-i * 9),
                Money.FromPiastres((6 - i) * 10_000)));
        var g = new FakeGateway
        {
            Build = (f, t) => new(f, t, F(60_000, 0, 0, 0), ProfitFigures.Empty, History: history),
        };
        var vm = new ProfitCardViewModel(g, () => Now);
        await vm.LoadAsync();

        vm.Bars.Count.ShouldBe(6);
        vm.HasBars.ShouldBeTrue();
        vm.BarsCaption.ShouldBe("آخر 6 فترات");
        vm.Bars.Single(b => b.IsCurrent).Label.ShouldBe(vm.PeriodLabel);
        vm.Bars.Max(b => b.Height).ShouldBe(54, 0.5);
    }

    [Fact]
    public async Task Editing_a_date_clears_the_shortcut_and_reloads()
    {
        var g = new FakeGateway();
        var vm = new ProfitCardViewModel(g, () => Now);
        await vm.LoadAsync();
        vm.IsCurrentMonthActive.ShouldBeTrue();

        vm.ToDate = new DateTime(2026, 11, 20);
        await vm.RefreshAsync();

        vm.ActivePreset.ShouldBeNull();
        vm.IsCurrentMonthActive.ShouldBeFalse();
        // The card reads a reversed range the right way round.
        g.Calls[^1].ShouldBe((new DateOnly(2026, 11, 20), new DateOnly(2026, 12, 1)));
    }

    [Fact]
    public async Task A_reversed_range_is_read_the_right_way_round()
    {
        var g = new FakeGateway();
        var vm = new ProfitCardViewModel(g, () => Now);
        vm.FromDate = new DateTime(2026, 12, 9);
        vm.ToDate = new DateTime(2026, 12, 1);
        await vm.RefreshAsync();

        g.Calls[^1].ShouldBe((new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 9)));
    }
}
