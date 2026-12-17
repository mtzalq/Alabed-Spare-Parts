using Alabed.Domain.Common;
using Alabed.Grid;
using Alabed.Presentation.Core.Products;
using Alabed.Presentation.Core.Sales;
using Alabed.Presentation.Core.StockCount;
using Shouldly;
using Xunit;

/// <summary>
/// The stock count screen asks the backend which surplus lines still need a typed unit cost BEFORE approving,
/// so a cost-less surplus never fails an approval the owner already confirmed.
/// </summary>
public class StockCountSurplusCostAskTests
{
    private sealed class FakeCount : IStockCountGateway
    {
        public readonly List<(Guid Session, IReadOnlyDictionary<Guid, decimal>? Costs)> Approvals = new();
        public IReadOnlyList<Guid> Need = [];
        public Guid Product { get; } = Guid.NewGuid();
        public Guid Unit { get; } = Guid.NewGuid();
        public Guid Session { get; } = Guid.NewGuid();

        public Task<bool> IsTrackingAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task<(Guid Id, string Number)> CreateSessionAsync(DateOnly date, CancellationToken ct = default) =>
            Task.FromResult((Session, "ج-1"));
        public Task<Quantity> BookQuantityAsync(Guid productId, CancellationToken ct = default) =>
            Task.FromResult(Quantity.FromThousandths(0));
        public Task SetCountAsync(Guid sessionId, Guid productId, Quantity counted, CancellationToken ct = default) =>
            Task.CompletedTask;
        public Task ApproveAsync(Guid sessionId, CancellationToken ct = default)
        {
            Approvals.Add((sessionId, null));
            return Task.CompletedTask;
        }
        public Task<IReadOnlyList<Guid>> SurplusNeedingCostAsync(Guid sessionId, CancellationToken ct = default) =>
            Task.FromResult(Need);
        public Task ApproveWithCostsAsync(Guid sessionId, IReadOnlyDictionary<Guid, decimal> unitCosts, CancellationToken ct = default)
        {
            Approvals.Add((sessionId, unitCosts));
            return Task.CompletedTask;
        }
    }

    private sealed class NoSearch : IProductSearch
    {
        public Task<IReadOnlyList<ProductHit>> SearchAsync(string text, int take, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ProductHit>>([]);
        public Task<ProductHit?> FindByBarcodeAsync(string barcode, CancellationToken ct = default) =>
            Task.FromResult<ProductHit?>(null);
    }

    private static async Task<(FakeCount Gateway, StockCountViewModel Vm)> CountedAsync()
    {
        var gateway = new FakeCount();
        var vm = new StockCountViewModel(gateway, new NoSearch(), () => new DateTime(2026, 12, 10, 9, 0, 0));
        vm.NewCount();
        await vm.PickAsync(new ProductHit(gateway.Product, gateway.Unit, "صنف جرد", "قطعة"));
        vm.CountText = "5";
        await vm.AddCountAsync();
        vm.IsError.ShouldBeFalse(vm.Message);
        return (gateway, vm);
    }

    [Fact]
    public async Task A_surplus_that_needs_a_cost_is_asked_for_before_the_approval_is_sent()
    {
        var (gateway, vm) = await CountedAsync();
        gateway.Need = [gateway.Product];

        await vm.AskApproveAsync();

        vm.IsAskingSurplusCost.ShouldBeTrue();
        vm.IsConfirming.ShouldBeFalse();
        vm.SurplusCosts.Single().Name.ShouldBe("صنف جرد");
        vm.SurplusCosts.Single().SurplusText.ShouldBe("5");
        gateway.Approvals.ShouldBeEmpty();   // nothing was approved yet

        vm.SurplusCosts[0].CostText = "12.50";
        await vm.ConfirmSurplusCostsAsync();

        vm.IsApproved.ShouldBeTrue();
        vm.IsAskingSurplusCost.ShouldBeFalse();
        gateway.Approvals.Single().Costs![gateway.Product].ShouldBe(12.50m);
    }

    [Fact]
    public async Task Nothing_needing_a_cost_leaves_the_normal_confirmation_in_place()
    {
        var (gateway, vm) = await CountedAsync();

        await vm.AskApproveAsync();

        vm.IsAskingSurplusCost.ShouldBeFalse();
        vm.IsConfirming.ShouldBeTrue();

        await vm.ConfirmApproveAsync();

        vm.IsApproved.ShouldBeTrue();
        gateway.Approvals.Single().Costs.ShouldBeNull();
    }

    [Fact]
    public async Task A_surplus_the_screen_cannot_show_is_refused_instead_of_approved_blind()
    {
        var (gateway, vm) = await CountedAsync();
        gateway.Need = [Guid.NewGuid()];   // an id that is not on the screen

        await vm.AskApproveAsync();

        vm.IsAskingSurplusCost.ShouldBeFalse();
        vm.IsConfirming.ShouldBeFalse();
        vm.IsError.ShouldBeTrue();
        gateway.Approvals.ShouldBeEmpty();
    }
}
