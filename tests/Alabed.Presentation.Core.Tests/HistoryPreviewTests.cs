using Alabed.Application;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.History;
using Alabed.Presentation.Core.Sales;
using Alabed.Printing;
using Shouldly;
using Xunit;

/// <summary>History screen "اعرض الفاتورة": opens the read-only stored-snapshot preview of one invoice (GEN-04).
/// Drafts point back to the invoice screen's drafts list; voided previews carry a ملغية note.</summary>
public class HistoryPreviewTests
{
    sealed class FakeGateway : IInvoiceHistoryGateway
    {
        public InvoiceHistoryKind GotKind; public Guid GotId;
        public InvoicePrintModel? Model;
        public Task<IReadOnlyList<InvoiceHistoryRow>> ListAsync(InvoiceHistoryKind kind, DocumentStatus? status, DateOnly? from, DateOnly? to, string? numberContains, CancellationToken ct = default)
            => Task.FromResult((IReadOnlyList<InvoiceHistoryRow>)Array.Empty<InvoiceHistoryRow>());
        public Task<InvoicePrintModel?> BuildPostedPrintModelAsync(InvoiceHistoryKind kind, Guid invoiceId, CancellationToken ct = default)
        { GotKind = kind; GotId = invoiceId; return Task.FromResult(Model); }
    }

    sealed class FakeInvoicePrinter : IInvoicePrinter
    {
        public InvoicePrintModel? Previewed;
        public void Preview(InvoicePrintModel model) => Previewed = model;
        public void PrintSilent(InvoicePrintModel model) { }
    }

    static InvoicePrintModel Model(string number) => new("محل", "", "فاتورة بيع", number, "29/11/2026", "شركة الفتح", "نقدي",
        [], "100.00", "0.00", "100.00", "100.00", "0.00", "مائة جنيه");

    static InvoiceHistoryListRow Row(DocumentStatus st, string? number = "1042") =>
        new(Guid.NewGuid(), number, new DateOnly(2026, 11, 29), null, "شركة الفتح", Money.FromPounds(100), Money.FromPounds(100), st);

    [Fact]
    public async Task A_posted_row_opens_its_stored_preview()
    {
        var gw = new FakeGateway { Model = Model("1042") };
        var printer = new FakeInvoicePrinter();
        var vm = new InvoiceHistoryViewModel(InvoiceHistoryKind.Purchases, gw) { Printer = printer };
        var row = Row(DocumentStatus.Posted);
        await vm.OpenInvoiceAsync(row);
        gw.GotKind.ShouldBe(InvoiceHistoryKind.Purchases);
        gw.GotId.ShouldBe(row.Id);
        printer.Previewed.ShouldBeSameAs(gw.Model);
        vm.IsError.ShouldBeFalse();
    }

    [Fact]
    public async Task A_draft_row_points_back_to_the_invoice_screen_drafts_list()
    {
        var gw = new FakeGateway { Model = Model("1042") };
        var printer = new FakeInvoicePrinter();
        var vm = new InvoiceHistoryViewModel(InvoiceHistoryKind.Sales, gw) { Printer = printer };
        await vm.OpenInvoiceAsync(Row(DocumentStatus.Draft, null));
        printer.Previewed.ShouldBeNull();
        vm.IsError.ShouldBeFalse();
        vm.Message.ShouldContain("زر المسودات");
    }

    [Fact]
    public async Task An_unpreviewable_document_reports_unavailable()
    {
        var gw = new FakeGateway { Model = null };
        var printer = new FakeInvoicePrinter();
        var vm = new InvoiceHistoryViewModel(InvoiceHistoryKind.Sales, gw) { Printer = printer };
        await vm.OpenInvoiceAsync(Row(DocumentStatus.Posted));
        printer.Previewed.ShouldBeNull();
        vm.IsError.ShouldBeTrue();
        vm.Message.ShouldBe("الفاتورة دي مش متاحة دلوقتي.");
    }

    [Fact]
    public async Task A_voided_preview_carries_the_cancelled_note()
    {
        var gw = new FakeGateway { Model = Model("1042") };
        var printer = new FakeInvoicePrinter();
        var vm = new InvoiceHistoryViewModel(InvoiceHistoryKind.Sales, gw) { Printer = printer };
        await vm.OpenInvoiceAsync(Row(DocumentStatus.Voided));
        printer.Previewed.ShouldNotBeNull();
        printer.Previewed!.FooterNote.ShouldContain("فاتورة ملغية");
    }

    [Fact]
    public async Task No_selected_row_asks_to_pick_one_first()
    {
        var vm = new InvoiceHistoryViewModel(InvoiceHistoryKind.Sales, new FakeGateway()) { Printer = new FakeInvoicePrinter() };
        await vm.OpenInvoiceAsync(null);
        vm.IsError.ShouldBeTrue();
        vm.Message.ShouldBe("اختار فاتورة من الجدول الأول.");
    }
}
