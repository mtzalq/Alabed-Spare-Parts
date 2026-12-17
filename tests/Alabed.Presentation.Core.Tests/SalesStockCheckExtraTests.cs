using Alabed.Application;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.Sales;
using Shouldly;
using Xunit;

/// <summary>Tester extras: unit-aware quantity check, fractional quantities, stale async answers, duplicate rows (owner note B/C, relayed by Main 2026-11-30).</summary>
public class SalesStockCheckExtraTests
{
    sealed class Gw : ISalesInvoiceGateway
    {
        public decimal OnHand = 100m;
        public bool Hold;                                   // true: checks wait until the test completes them
        public List<(decimal Qty, decimal Factor, TaskCompletionSource<(bool, decimal, string?)> Tcs)> Calls = [];
        public Task<(bool Ok, decimal OnHand, string? Message)> CheckCanSellAsync(Guid productId, decimal quantity = 0m, decimal factor = 1m, CancellationToken ct = default)
        {
            var tcs = new TaskCompletionSource<(bool, decimal, string?)>();
            Calls.Add((quantity, factor, tcs));
            if (!Hold) tcs.SetResult(Answer(quantity, factor));
            return tcs.Task;
        }
        public (bool, decimal, string?) Answer(decimal q, decimal f) =>
            OnHand <= 0 ? (false, OnHand, "رصيده صفر") : q * f > OnHand ? (false, OnHand, $"الرصيد المتاح {OnHand} بس") : (true, OnHand, null);
        public Task<PriceSuggestion?> SuggestPriceAsync(Guid u, Guid? c, CancellationToken ct = default) => Task.FromResult<PriceSuggestion?>(null);
        public Task<Guid> SaveDraftAsync(CreateSalesInvoiceInput i, CancellationToken ct = default) => Task.FromResult(Guid.NewGuid());
        public Task<PostResult> PostAsync(Guid id, PostSalesOptions o, CancellationToken ct = default) => Task.FromResult(new PostResult("1", []));
    }

    static readonly Guid P = Guid.NewGuid();
    static ProductHit Piece() => new(P, Guid.NewGuid(), "بلية", "قطعة", DefaultPrice: Money.FromPiastres(1000), BasePerUnit: 1m);
    static ProductHit Box() => new(P, Guid.NewGuid(), "بلية", "علبة", DefaultPrice: Money.FromPiastres(10000), BasePerUnit: 12m);

    static async Task<(SalesInvoiceViewModel Vm, Gw Gw, SalesLineViewModel Line)> Start(decimal onHand = 100m)
    {
        var gw = new Gw { OnHand = onHand };
        var piece = Piece(); var box = Box();
        var vm = new SalesInvoiceViewModel(new InMemoryProductIndex([piece, box]), gw, () => new DateTime(2026, 11, 30, 10, 0, 0, DateTimeKind.Utc));
        await vm.AddProductAsync(piece, [piece, box]);
        gw.Calls.Clear();
        return (vm, gw, vm.Lines[0]);
    }

    [Fact]
    public async Task Typed_quantity_in_boxes_is_checked_with_the_box_factor()
    {
        var (vm, gw, line) = await Start(100m);   // 100 pieces = 8 boxes + 4
        vm.ApplyQuantityText(line, "8علبة");
        await Task.Yield();
        gw.Calls.Last().Qty.ShouldBe(8m); gw.Calls.Last().Factor.ShouldBe(12m);
        line.Quantity.ToUnits().ShouldBe(8m);          // 96 <= 100 ok
        vm.ApplyQuantityText(line, "9علبة");           // 108 > 100
        await Task.Delay(50);
        line.Quantity.ToUnits().ShouldBe(8m);          // refused, back to the previous quantity
        vm.StatusMessage.ShouldContain("الرصيد");
    }

    [Theory]
    [InlineData("0.5", 0.5)] [InlineData("2.5", 2.5)] [InlineData("0.001", 0.001)] [InlineData("100", 100)]
    public async Task Fractional_quantities_reach_the_check_exactly_and_pass_within_balance(string text, double expected)
    {
        var (vm, gw, line) = await Start(100m);
        vm.ApplyQuantityText(line, text);
        await Task.Delay(30);
        gw.Calls.Last().Qty.ShouldBe((decimal)expected);
        line.Quantity.ToUnits().ShouldBe((decimal)expected);
    }

    [Fact]
    public async Task One_thousandth_over_the_balance_is_refused()
    {
        var (vm, gw, line) = await Start(100m);
        vm.ApplyQuantityText(line, "100.001");
        await Task.Delay(30);
        line.Quantity.ToUnits().ShouldBe(1m);   // reverted to the initial 1
    }

    [Fact]
    public async Task A_late_refusal_for_an_old_edit_must_not_undo_a_newer_valid_edit()
    {
        var (vm, gw, line) = await Start(10m);
        gw.Hold = true;
        vm.ApplyQuantityText(line, "50");    // call 0, will be refused
        vm.ApplyQuantityText(line, "3");     // call 1, ok
        gw.Calls[1].Tcs.SetResult(gw.Answer(3m, 1m));
        await Task.Delay(30);
        gw.Calls[0].Tcs.SetResult(gw.Answer(50m, 1m));   // arrives late
        await Task.Delay(30);
        line.Quantity.ToUnits().ShouldBe(3m, "the stale answer to 50 must be ignored");
    }

    [Fact]
    public async Task A_late_answer_after_the_line_was_removed_does_nothing_and_does_not_throw()
    {
        var (vm, gw, line) = await Start(10m);
        gw.Hold = true;
        vm.ApplyQuantityText(line, "50");
        vm.Lines.Remove(line);
        gw.Calls[0].Tcs.SetResult(gw.Answer(50m, 1m));
        await Task.Delay(30);
        vm.Lines.Count.ShouldBe(0);
    }

    [Fact]
    public async Task A_late_refusal_computed_for_the_old_unit_must_not_revert_a_newer_unit_choice()
    {
        var (vm, gw, line) = await Start(100m);
        gw.Hold = true;
        vm.ApplyQuantityText(line, "9علبة");   // 108: refused, but slow
        vm.ApplyQuantityText(line, "2علبة");   // 24: fine
        gw.Calls[1].Tcs.SetResult(gw.Answer(2m, 12m));
        await Task.Delay(30);
        gw.Calls[0].Tcs.SetResult(gw.Answer(9m, 12m));
        await Task.Delay(30);
        line.Quantity.ToUnits().ShouldBe(2m);
        line.UnitName.ShouldBe("علبة");
    }

    [Fact]
    public async Task Two_rows_of_one_product_are_checked_together_not_row_by_row()
    {
        var (vm, gw, line) = await Start(10m);
        var piece = Piece();
        await vm.AddProductAsync(piece, [piece]);   // second row, same product
        var second = vm.Lines[1];
        vm.ApplyQuantityText(line, "6");
        // The stock check runs in the background. Wait for the first row's check to settle (deterministic: poll the state, no fixed sleep), then type the second row.
        await WaitUntilAsync(() => line.Quantity.ToUnits() == 6m);
        vm.ApplyQuantityText(second, "6");           // 6 + 6 > 10 in total: the second row must be rolled back
        // Polling with a generous 10 s ceiling instead of a 30 ms sleep: under a loaded full run the background check can take longer than a short fixed delay.
        await WaitUntilAsync(() => line.Quantity.ToUnits() + second.Quantity.ToUnits() <= 10m);
        (line.Quantity.ToUnits() + second.Quantity.ToUnits()).ShouldBeLessThanOrEqualTo(10m,
            "aggregate of duplicate rows must not exceed the balance (otherwise it is only caught at posting)");
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!condition() && DateTime.UtcNow < until) await Task.Delay(10);
    }
}
