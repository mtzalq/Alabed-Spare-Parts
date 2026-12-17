using Microsoft.Extensions.DependencyInjection;
using Alabed.Application;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.Purchases;
using Alabed.Presentation.Core.Sales;
using Shouldly;
using Xunit;

/// <summary>Tester extras: owner note C (add row) on both screens, and atomic rollback of a refused unit/quantity edit on sales.</summary>
public class StagedRowExtraTests
{
    /// <summary>Condition polling: wait until the condition holds, bounded.
    /// Positive expectations poll; the assertions right after still decide pass/fail with actual values.</summary>
    static async Task Until(Func<bool> cond, int timeoutMs = 5000)
    { var sw = System.Diagnostics.Stopwatch.StartNew(); while (!cond() && sw.ElapsedMilliseconds < timeoutMs) await Task.Delay(20); }

    sealed class Gw : ISalesInvoiceGateway
    {
        public decimal OnHand = 100m;
        public Money? Suggested;
        public List<(decimal Qty, decimal Factor)> Calls = [];
        public Task<(bool Ok, decimal OnHand, string? Message)> CheckCanSellAsync(Guid productId, decimal quantity = 0m, decimal factor = 1m, CancellationToken ct = default)
        {
            Calls.Add((quantity, factor));
            return Task.FromResult(OnHand <= 0 ? (false, OnHand, "رصيده صفر") : quantity * factor > OnHand ? (false, OnHand, $"الرصيد المتاح {OnHand} بس") : (true, OnHand, (string?)null));
        }
        public Task<PriceSuggestion?> SuggestPriceAsync(Guid u, Guid? c, CancellationToken ct = default) =>
            Task.FromResult(Suggested is { } m ? new PriceSuggestion(m, "اختبار") : null);
        public Task<Guid> SaveDraftAsync(CreateSalesInvoiceInput i, CancellationToken ct = default) => Task.FromResult(Guid.NewGuid());
        public Task<PostResult> PostAsync(Guid id, PostSalesOptions o, CancellationToken ct = default) => Task.FromResult(new PostResult("1", []));
    }
    static readonly Guid P = Guid.NewGuid();
    static ProductHit Piece() => new(P, Guid.NewGuid(), "بلية", "قطعة", DefaultPrice: Money.FromPiastres(1000), BasePerUnit: 1m);
    static ProductHit Box() => new(P, Guid.NewGuid(), "بلية", "علبة", DefaultPrice: Money.FromPiastres(10000), BasePerUnit: 12m);
    static (SalesInvoiceViewModel Vm, Gw Gw, ProductHit Piece, ProductHit Box) Sales(decimal onHand = 100m)
    {
        var gw = new Gw { OnHand = onHand }; var p = Piece(); var b = Box();
        return (new SalesInvoiceViewModel(new InMemoryProductIndex([p, b]), gw, () => new DateTime(2026, 11, 30, 10, 0, 0, DateTimeKind.Utc)), gw, p, b);
    }

    // ---------- sales add row ----------
    [Fact]
    public async Task Sales_add_row_stages_shows_balance_price_and_total_and_adds_on_commit()
    {
        var (vm, gw, p, b) = Sales(100m);
        await vm.BeginAddAsync(p, [p, b]);
        vm.HasPendingAdd.ShouldBeTrue();
        vm.PendingProductText.ShouldContain("بلية");
        vm.PickedBalanceText.ShouldContain("100");
        vm.AddQtyText.ShouldBe("1"); vm.AddPriceText.ShouldBe("10.00"); vm.AddLineTotalText.ShouldBe("10.00");
        vm.AddQtyText = "3"; vm.AddLineTotalText.ShouldBe("30.00");
        vm.AddPriceText = "12.5"; vm.AddLineTotalText.ShouldBe("37.50");
        vm.Lines.Count.ShouldBe(0);                      // nothing added until commit
        await vm.CommitPendingAddCommand.ExecuteAsync(null);
        vm.Lines.Count.ShouldBe(1);
        vm.Lines[0].Quantity.ToUnits().ShouldBe(3m); vm.Lines[0].Price.Piastres.ShouldBe(1250);
        vm.HasPendingAdd.ShouldBeFalse(); vm.AddQtyText.ShouldBe("1"); vm.AddPriceText.ShouldBe(""); vm.AddLineTotalText.ShouldBe("");
    }

    [Fact]
    public async Task Sales_add_row_refuses_a_quantity_over_the_balance_and_keeps_the_row_staged()
    {
        var (vm, gw, p, b) = Sales(10m);
        await vm.BeginAddAsync(p, [p, b]);
        vm.AddQtyText = "11";
        await vm.CommitPendingAddCommand.ExecuteAsync(null);
        vm.Lines.Count.ShouldBe(0); vm.IsError.ShouldBeTrue(); vm.HasPendingAdd.ShouldBeTrue();
        vm.AddQtyText = "10";
        await vm.CommitPendingAddCommand.ExecuteAsync(null);
        vm.Lines.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Sales_add_row_box_text_uses_the_box_unit_and_factor_and_counts_other_rows_of_the_product()
    {
        var (vm, gw, p, b) = Sales(100m);          // 8 boxes + 4 pieces
        await vm.BeginAddAsync(p, [p, b]);
        vm.AddQtyText = "5علبة";                    // 60 base
        await vm.CommitPendingAddCommand.ExecuteAsync(null);
        vm.Lines[0].UnitName.ShouldBe("علبة"); gw.Calls.Last().Factor.ShouldBe(12m);
        await vm.BeginAddAsync(p, [p, b]);
        vm.AddQtyText = "41";                       // 60 + 41 = 101 > 100 in base units
        await vm.CommitPendingAddCommand.ExecuteAsync(null);
        vm.Lines.Count.ShouldBe(1, "aggregate with the existing box row exceeds the balance");
        vm.AddQtyText = "40";
        await vm.CommitPendingAddCommand.ExecuteAsync(null);
        vm.Lines.Count.ShouldBe(2);
    }

    [Fact]
    public async Task Sales_add_row_empty_price_uses_the_suggestion_then_default_and_escape_drops_the_row()
    {
        var (vm, gw, p, b) = Sales(100m);
        gw.Suggested = Money.FromPiastres(777);
        await vm.BeginAddAsync(p, [p, b]);
        vm.AddPriceText = "";
        await vm.CommitPendingAddCommand.ExecuteAsync(null);
        vm.Lines[0].Price.Piastres.ShouldBe(777);
        await vm.BeginAddAsync(p, [p, b]);
        vm.CancelPendingAddCommand.Execute(null);
        vm.HasPendingAdd.ShouldBeFalse(); vm.Lines.Count.ShouldBe(1);
        vm.AddQtyText = "abc"; await vm.BeginAddAsync(p, [p, b]); vm.AddQtyText = "abc";
        await vm.CommitPendingAddCommand.ExecuteAsync(null);
        vm.IsError.ShouldBeTrue(); vm.Lines.Count.ShouldBe(1); vm.HasPendingAdd.ShouldBeTrue();
    }

    [Fact]
    public async Task Sales_add_row_for_a_product_with_zero_balance_is_not_staged()
    {
        var (vm, gw, p, b) = Sales(0m);
        await vm.BeginAddAsync(p, [p, b]);
        vm.HasPendingAdd.ShouldBeFalse(); vm.IsError.ShouldBeTrue();
    }

    // ---------- sales: refused edit rolls back everything it changed ----------
    [Fact]
    public async Task Refused_box_edit_restores_unit_quantity_and_price_together()
    {
        var (vm, gw, p, b) = Sales(100m);
        await vm.AddProductAsync(p, [p, b]);
        var line = vm.Lines[0];
        var q0 = line.Quantity; var price0 = line.Price; var unit0 = line.UnitName;
        vm.ApplyQuantityText(line, "9علبة").ShouldBeTrue();   // 108 base > 100 (parsed: the unit switches first)
        line.UnitName.ShouldBe("علبة");                       // optimistic switch before the answer
        await Until(() => line.Quantity == q0 && line.UnitName == unit0 && line.Price == price0);   // the async rollback lands; no fixed sleep
        line.Quantity.ShouldBe(q0);
        line.UnitName.ShouldBe(unit0, "a refused edit must not keep the new unit");
        line.Price.ShouldBe(price0, "a refused edit must not keep the typed price");
    }

    [Fact]
    public async Task Rapid_edits_refused_then_accepted_then_refused_end_in_the_last_accepted_state()
    {
        var (vm, gw, p, b) = Sales(100m);
        await vm.AddProductAsync(p, [p, b]);
        var line = vm.Lines[0];
        vm.ApplyQuantityText(line, "2علبة");                            // ok: 24 (state is set synchronously; the async check only confirms)
        line.UnitName.ShouldBe("علبة"); line.Quantity.ToUnits().ShouldBe(2m);
        vm.ApplyQuantityText(line, "9علبة");                           // refused: async rollback back to 2 boxes
        await Until(() => line.UnitName == "علبة" && line.Quantity.ToUnits() == 2m);
        line.UnitName.ShouldBe("علبة"); line.Quantity.ToUnits().ShouldBe(2m);
        vm.ApplyQuantityText(line, "30قطعة");                          // ok: 30 pieces (synchronous again)
        line.UnitName.ShouldBe("قطعة"); line.Quantity.ToUnits().ShouldBe(30m);
        vm.ApplyQuantityText(line, "101");                             // refused: async rollback back to 30 pieces
        await Until(() => line.UnitName == "قطعة" && line.Quantity.ToUnits() == 30m);
        line.UnitName.ShouldBe("قطعة"); line.Quantity.ToUnits().ShouldBe(30m);
    }

    // ---------- purchase add row (real host) ----------
    static async Task<(PurchaseInvoiceViewModel Vm, ProductHit Hit, ProductHit HitWithCost, IDisposable Host, string File)> Purchase()
    {
        var file = Path.Combine(Path.GetTempPath(), $"alabed-{Guid.NewGuid():N}.db");
        var host = AppHost.Build(file);
        await AppHost.InitializeDatabaseAsync(host.Services);
        var vm = host.Services.GetRequiredService<PurchaseInvoiceViewModel>();
        await vm.LoadAsync();
        var a = new ProductHit(Guid.NewGuid(), Guid.NewGuid(), "بلية", "قطعة");
        var c = new ProductHit(Guid.NewGuid(), Guid.NewGuid(), "مسمار", "علبة", DefaultCost: Money.FromPiastres(2500));
        return (vm, a, c, host, file);
    }

    [Fact]
    public async Task Purchase_add_row_stages_shows_total_adds_and_clears_and_default_cost_prefills()
    {
        var (vm, a, c, host, file) = await Purchase();
        using (host)
        {
            vm.PickResultCommand.Execute(c);
            vm.HasPendingAdd.ShouldBeTrue(); vm.PendingProductText.ShouldBe("مسمار (علبة)");
            vm.AddPriceText.ShouldBe("25");
            vm.AddQtyText = "4"; vm.AddLineTotalText.ShouldBe("100.00");
            vm.AddPriceText = "26.5"; vm.AddLineTotalText.ShouldBe("106.00");
            vm.Lines.Count.ShouldBe(0);
            vm.CommitPendingAddCommand.Execute(null);
            vm.Lines.Count.ShouldBe(1);
            vm.Lines[0].Quantity.ToUnits().ShouldBe(4m); vm.Lines[0].Cost.Piastres.ShouldBe(2650);
            vm.HasPendingAdd.ShouldBeFalse(); vm.AddQtyText.ShouldBe("1"); vm.AddPriceText.ShouldBe(""); vm.AddLineTotalText.ShouldBe("");
            vm.Total.Piastres.ShouldBe(10600);
        }
    }

    [Fact]
    public async Task Purchase_add_row_same_unit_twice_merges_quantities_and_empty_cost_stays_empty_without_a_default()
    {
        var (vm, a, c, host, file) = await Purchase();
        using (host)
        {
            vm.PickResultCommand.Execute(a); vm.AddQtyText = "2"; vm.AddPriceText = "5";
            vm.CommitPendingAddCommand.Execute(null);
            vm.PickResultCommand.Execute(a); vm.AddQtyText = "3"; vm.AddPriceText = "";    // no price typed: keep the old cost
            vm.CommitPendingAddCommand.Execute(null);
            vm.Lines.Count.ShouldBe(1);
            vm.Lines[0].Quantity.ToUnits().ShouldBe(5m); vm.Lines[0].Cost.Piastres.ShouldBe(500);

            vm.PickResultCommand.Execute(c); vm.AddPriceText = "";                          // default exists -> line gets it
            vm.AddQtyText = "1"; vm.AddPriceText = "";
            vm.CommitPendingAddCommand.Execute(null);
            vm.Lines[1].Cost.Piastres.ShouldBe(2500);
        }
    }

    [Fact]
    public async Task Purchase_add_row_bad_quantity_or_price_keeps_it_staged_and_escape_drops_it()
    {
        var (vm, a, c, host, file) = await Purchase();
        using (host)
        {
            vm.PickResultCommand.Execute(a);
            vm.AddQtyText = "xyz"; vm.CommitPendingAddCommand.Execute(null);
            vm.IsError.ShouldBeTrue(); vm.HasPendingAdd.ShouldBeTrue(); vm.Lines.Count.ShouldBe(0);
            vm.AddQtyText = "2"; vm.AddPriceText = "ab"; vm.CommitPendingAddCommand.Execute(null);
            vm.IsError.ShouldBeTrue(); vm.HasPendingAdd.ShouldBeTrue(); vm.Lines.Count.ShouldBe(0);
            vm.CancelPendingAddCommand.Execute(null);
            vm.HasPendingAdd.ShouldBeFalse(); vm.AddQtyText.ShouldBe("1");
            vm.CommitPendingAddCommand.Execute(null);                                        // nothing staged: no-op
            vm.Lines.Count.ShouldBe(0);
            vm.AddQtyText = "1,5"; vm.PickResultCommand.Execute(a); vm.AddQtyText = "1.5"; vm.AddPriceText = "2";
            vm.AddLineTotalText.ShouldBe("3.00");                                            // fractional quantity
        }
    }
}
