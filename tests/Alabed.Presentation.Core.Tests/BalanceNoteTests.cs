using Alabed.Application;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.Sales;
using Alabed.Printing;
using Shouldly;
using Xunit;

public class BalanceNoteTests
{
    sealed class Gw((Money, Money)? note, bool throws = false) : ISalesInvoiceGateway
    {
        public Task<PriceSuggestion?> SuggestPriceAsync(Guid u, Guid? c, CancellationToken ct = default) => Task.FromResult<PriceSuggestion?>(null);
        public Task<Guid> SaveDraftAsync(CreateSalesInvoiceInput i, CancellationToken ct = default) => Task.FromResult(Guid.NewGuid());
        public Task<PostResult> PostAsync(Guid id, PostSalesOptions o, CancellationToken ct = default) => Task.FromResult(new PostResult("7", []));
        public Task<(Money Previous, Money After)?> GetBalanceNoteAsync(Guid invoiceId, CancellationToken ct = default)
            => throws ? throw new DomainException("draft") : Task.FromResult(note);
    }
    sealed class Printer : IInvoicePrinter { public InvoicePrintModel? Last; public void Preview(InvoicePrintModel m) => Last = m; public void PrintSilent(InvoicePrintModel m) => Last = m; }

    static async Task<InvoicePrintModel?> PostAndPreview(ISalesInvoiceGateway gw)
    {
        var vm = new SalesInvoiceViewModel(new InMemoryProductIndex([]), gw, () => DateTime.UtcNow) { Printer = new Printer() };
        await vm.AddProductAsync(new ProductHit(Guid.NewGuid(), Guid.NewGuid(), "بلية 6204", "قطعة", DefaultPrice: Money.FromPiastres(10000)));
        vm.ReceivedText = "100";
        await vm.SaveAndPostAsync();
        vm.IsError.ShouldBeFalse(vm.StatusMessage);
        vm.HandleAction("print");
        return ((Printer)vm.Printer!).Last;
    }

    [Fact] public void Text_says_debit_and_credit_with_both_balances()
    {
        Fmt.BalanceNote((Money.FromPiastres(225000), Money.FromPiastres(285000))).ShouldBe("الرصيد السابق: 2,250.00 مدين\nالرصيد بعد الفاتورة: 2,850.00 مدين");
        Fmt.BalanceNote((Money.FromPiastres(-5000), Money.FromPiastres(0))).ShouldBe("الرصيد السابق: 50.00 دائن\nالرصيد بعد الفاتورة: 0.00 مدين");
    }

    [Fact] public async Task Posted_invoice_print_carries_the_balance_lines()
    {
        var m = await PostAndPreview(new Gw((Money.FromPiastres(0), Money.FromPiastres(50000))));
        m!.BalanceNote.ShouldBe("الرصيد السابق: 0.00 مدين\nالرصيد بعد الفاتورة: 500.00 مدين");
    }

    [Fact] public async Task Cash_customer_or_lookup_failure_prints_without_balance_lines()
    {
        (await PostAndPreview(new Gw(null)))!.BalanceNote.ShouldBeNull();
        (await PostAndPreview(new Gw(null, throws: true)))!.BalanceNote.ShouldBeNull();
    }
}
