using Alabed.Application;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.Parties;
using Alabed.Presentation.Core.Purchases;
using Alabed.Presentation.Core.Returns;
using Alabed.Presentation.Core.Sales;
using Shouldly;
using Xunit;

/// C: the purchase add row — staging, totals, Enter commit, Escape, and validation failures keeping the staged item.
public class PurchaseStagedRowTests
{
    sealed class Gw : IPurchaseInvoiceGateway
    {
        public List<SupplierBriefRow> Brief = [];
        public Task<IReadOnlyList<SupplierBriefRow>> SupplierBriefAsync(Guid supplierId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<SupplierBriefRow>>(Brief);
        public Task<IReadOnlyList<PaymentMethodOption>> PaymentMethodsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<PaymentMethodOption>>([]);
        public Task<PurchasePosted> PostAsync(CreatePurchaseInvoiceInput input, decimal paidPounds, Guid? paymentMethodId, CancellationToken ct = default) => throw new NotSupportedException();
    }

    sealed class Parties : IPartiesGateway
    {
        public Task<IReadOnlyList<PartyRow>> SearchAsync(string? q, PartyType? only, bool inc, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<PartyRow>>([]);
        public Task<PartyRow> AddAsync(string n, PartyType t, string? p, string? a, CancellationToken ct = default) => throw new NotSupportedException();
        public Task UpdateAsync(Guid id, string n, PartyType t, string? p, string? a, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SetActiveAsync(Guid id, bool active, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AddOpeningBalanceAsync(Guid id, long p, BalanceSide s, DateOnly d, CancellationToken ct = default) => throw new NotSupportedException();
    }

    static readonly Guid Prod = Guid.NewGuid(), Unit = Guid.NewGuid();
    static ProductHit Hit() => new(Prod, Unit, "بلية", "قطعة", DefaultCost: Money.FromPiastres(500));
    static PurchaseInvoiceViewModel Make(ProductHit hit) =>
        new(new Gw(), new InMemoryProductIndex([hit]), new Parties(), () => new DateTime(2026, 11, 30, 10, 0, 0, DateTimeKind.Utc));

    [Fact]
    public async Task Picking_a_product_stages_it_with_its_default_cost_and_a_live_total()
    {
        var hit = Hit();
        var vm = Make(hit);
        vm.SearchText = "بلية";
        await vm.SubmitSearchAsync();
        vm.HasPendingAdd.ShouldBeTrue();
        vm.PendingProductText.ShouldContain("بلية");
        vm.AddQtyText.ShouldBe("1");
        vm.AddPriceText.ShouldBe("5");
        vm.AddLineTotalText.ShouldContain("5");
        vm.Lines.ShouldBeEmpty();                       // nothing is added before the price Enter
        vm.AddQtyText = "4"; vm.AddPriceText = "6.50";
        vm.AddLineTotalText.ShouldContain("26");
    }

    [Fact]
    public async Task Enter_on_the_price_adds_the_line_and_clears_the_row()
    {
        var hit = Hit();
        var vm = Make(hit);
        vm.SearchText = "بلية"; await vm.SubmitSearchAsync();
        vm.AddQtyText = "3"; vm.AddPriceText = "7.25";
        vm.CommitPendingAddCommand.Execute(null);
        vm.HasPendingAdd.ShouldBeFalse();
        var line = vm.Lines.Single();
        line.Quantity.ToUnits().ShouldBe(3m);
        line.Cost.Piastres.ShouldBe(725);
        vm.Subtotal.Piastres.ShouldBe(2175);
        vm.SearchText.ShouldBe("");
    }

    [Fact]
    public async Task A_second_commit_of_the_same_unit_merges_into_the_existing_line()
    {
        var hit = Hit();
        var vm = Make(hit);
        vm.SearchText = "بلية"; await vm.SubmitSearchAsync();
        vm.AddQtyText = "2"; vm.CommitPendingAddCommand.Execute(null);
        vm.SearchText = "بلية"; await vm.SubmitSearchAsync();
        vm.AddQtyText = "3"; vm.AddPriceText = "9";
        vm.CommitPendingAddCommand.Execute(null);
        vm.Lines.Count.ShouldBe(1);
        vm.Lines[0].Quantity.ToUnits().ShouldBe(5m);
        vm.Lines[0].Cost.Piastres.ShouldBe(900);        // the typed cost replaces the older one
    }

    [Fact]
    public async Task Escape_drops_the_staged_product_without_adding_a_line()
    {
        var vm = Make(Hit());
        vm.SearchText = "بلية"; await vm.SubmitSearchAsync();
        vm.HasPendingAdd.ShouldBeTrue();
        vm.CancelPendingAddCommand.Execute(null);
        vm.HasPendingAdd.ShouldBeFalse();
        vm.Lines.ShouldBeEmpty();
        vm.AddLineTotalText.ShouldBe("");
    }

    // E (purchases): picking a supplier shows his previous purchase invoices; a new invoice hides them.
    [Fact]
    public async Task Picking_a_supplier_shows_his_invoice_brief()
    {
        var vm = Make(Hit());
        var gw = new Gw();
        gw.Brief = [new SupplierBriefRow(Guid.NewGuid(), "12", new DateOnly(2026, 11, 25), new TimeOnly(9, 5), 4, Money.FromPiastres(75_000))];
        var vm2 = new PurchaseInvoiceViewModel(gw, new InMemoryProductIndex([Hit()]), new Parties(), () => DateTime.Now);
        vm2.SupplierId = Guid.NewGuid();
        await vm2.RefreshSupplierBriefAsync();
        vm2.IsShowingSupplierBrief.ShouldBeTrue();
        vm2.SupplierBriefItems.Single().Text.ShouldContain("25/11/2026");
        vm2.SupplierBriefItems.Single().Text.ShouldContain("9:05 ص");
        vm2.SupplierBriefItems.Single().Text.ShouldContain("4 أصناف");
        vm2.NewInvoice();
        vm2.IsShowingSupplierBrief.ShouldBeFalse();
    }

    [Theory]
    [InlineData("abc", "5", "الكمية")]
    [InlineData("2", "خمسة", "السعر")]
    public async Task A_validation_failure_keeps_the_staged_product_and_adds_nothing(string qty, string price, string word)
    {
        var vm = Make(Hit());
        vm.SearchText = "بلية"; await vm.SubmitSearchAsync();
        vm.AddQtyText = qty; vm.AddPriceText = price;
        vm.CommitPendingAddCommand.Execute(null);
        vm.HasPendingAdd.ShouldBeTrue();                // the row stays staged so the user fixes the typo
        vm.Lines.ShouldBeEmpty();
        vm.Message.ShouldContain(word);
    }
}
