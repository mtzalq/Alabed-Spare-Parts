using Alabed.Domain.Common;
using Alabed.Presentation.Core;
using Alabed.Presentation.Core.Dashboard;
using Shouldly;
using Xunit;

/// <summary>
/// The manager list at the top of the home screen (owner direction 2, Dec 10): it carries only real work
/// from the backend, most urgent first, and each row opens the screen that answers it.
/// </summary>
public class DashboardManagerTests
{
    private sealed class FakeDashboard : IDashboardGateway
    {
        public DashboardData Data = new(Money.Zero, Money.Zero, Money.Zero, Money.Zero, Money.Zero,
            Money.Zero, Money.Zero, 0, []);
        public Exception? Fail;

        public Task<DashboardData> GetAsync(int topDebtors, CancellationToken ct = default) =>
            Fail is null ? Task.FromResult(Data) : Task.FromException<DashboardData>(Fail);
    }

    private sealed class EmptyProfit : IProfitCardGateway
    {
        public Task<ProfitCardData> GetAsync(DateOnly from, DateOnly to, CancellationToken ct = default) =>
            Task.FromResult(new ProfitCardData(from, to, ProfitFigures.Empty, ProfitFigures.Empty));
    }

    private static Money P(long piastres) => Money.FromPiastres(piastres);

    private static DashboardViewModel Vm(FakeDashboard g) =>
        new(g, new EmptyProfit(), () => new DateTime(2026, 12, 10, 9, 0, 0));

    [Fact]
    public async Task Quiet_day_leaves_the_manager_list_empty_and_says_so()
    {
        var vm = Vm(new FakeDashboard());

        await vm.LoadAsync();

        vm.Actions.ShouldBeEmpty();
        vm.HasActions.ShouldBeFalse();
        vm.HasNoActions.ShouldBeTrue();
        vm.ActionsCountText.ShouldBe("");
        vm.IsLoadingActions.ShouldBeFalse();
    }

    [Fact]
    public async Task Rows_come_from_the_backend_numbers_most_urgent_first()
    {
        var g = new FakeDashboard
        {
            Data = new DashboardData(P(0), P(0), P(0), P(100000), P(50000), P(200000), P(75000), 3,
                [new DebtorRow("أحمد", P(120000), 40), new DebtorRow("سامي", P(5000), 0)], null, 2),
        };
        var vm = Vm(g);

        await vm.LoadAsync();

        vm.Actions.Select(a => a.Title).ShouldBe(
        [
            "شيكات عليك متأخرة",
            "شيكات ليك متأخرة",
            "مديونية أحمد",
            "أصناف تحت الحد الأدنى",
            "حركات بتاريخ تقريبي",
        ]);
        vm.Actions[0].AmountText.ShouldBe("750 ج");
        vm.Actions[0].Severity.ShouldBe("danger");
        vm.Actions[0].Target.ShouldBe(NavCatalog.Cheques);
        vm.Actions[1].Target.ShouldBe(NavCatalog.Cheques);
        vm.Actions[2].Target.ShouldBe(NavCatalog.Parties);
        vm.Actions[2].Detail.ShouldBe("أقدم فاتورة عليها 40 يوم");
        vm.Actions[3].Target.ShouldBe(NavCatalog.Inventory);
        vm.Actions[3].HasAmount.ShouldBeFalse();
        vm.Actions[4].Target.ShouldBe(NavCatalog.Reports);
        vm.HasActions.ShouldBeTrue();
        vm.ActionsCountText.ShouldBe("5 حاجات");
    }

    [Fact]
    public async Task A_debtor_that_is_not_late_gets_no_row()
    {
        var g = new FakeDashboard
        {
            Data = new DashboardData(P(0), P(0), P(0), P(0), P(0), P(0), P(0), 0,
                [new DebtorRow("سامي", P(5000), 0)]),
        };
        var vm = Vm(g);

        await vm.LoadAsync();

        vm.Actions.ShouldBeEmpty();
        vm.Debtors.Single().Name.ShouldBe("سامي"); // still in the list behind the screen, just not work to do
    }

    [Fact]
    public async Task Open_command_opens_the_screen_the_row_points_at()
    {
        var g = new FakeDashboard
        {
            Data = new DashboardData(P(0), P(0), P(0), P(0), P(0), P(0), P(25000), 0, []),
        };
        var vm = Vm(g);
        await vm.LoadAsync();
        NavItem? went = null;
        vm.Navigate = item => went = item;

        vm.OpenCommand.Execute(vm.Actions.Single());

        went.ShouldBe(NavCatalog.Cheques);
    }

    [Fact]
    public async Task The_full_card_stays_closed_on_the_manager_screen()
    {
        var vm = Vm(new FakeDashboard());

        await vm.LoadAsync();

        vm.ShowFullCard.ShouldBeFalse();
    }

    [Fact]
    public async Task A_failed_read_never_looks_like_a_quiet_day()
    {
        var g = new FakeDashboard { Fail = new InvalidOperationException("database is not reachable") };
        var vm = Vm(g);

        await Should.ThrowAsync<InvalidOperationException>(() => vm.LoadAsync());

        vm.HasActionsError.ShouldBeTrue();
        vm.HasNoActions.ShouldBeFalse();   // the card must not claim there is nothing to do
        vm.HasActions.ShouldBeFalse();
        vm.IsLoadingActions.ShouldBeFalse();
        vm.ActionsCountText.ShouldBe("");
    }
}
