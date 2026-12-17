using Alabed.Domain.Common;
using Alabed.Presentation.Core.Import;
using Alabed.Presentation.Core.Setup;
using Shouldly;
using Xunit;

public class ItemImportScreenTests
{
    private sealed class FakeGateway : IItemImportGateway
    {
        public List<string> Rows = ["name", "بلية", "  بلية ", "شمعة", "", "فلتر   زيت", "موجود"];
        public HashSet<string> Existing = ["موجود"];
        public List<string>? Imported; public Exception? FailImport; public Exception? FailRead;
        public Task<IReadOnlyList<string>> ReadRowsAsync(string path, CancellationToken ct = default) => FailRead is null ? Task.FromResult<IReadOnlyList<string>>(Rows) : throw FailRead;
        public Task<IReadOnlySet<string>> ExistingNamesAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlySet<string>>(Existing);
        public Task<int> ImportAsync(IReadOnlyList<string> names, CancellationToken ct = default) { if (FailImport is not null) throw FailImport; Imported = names.ToList(); return Task.FromResult(names.Count); }
    }

    [Fact]
    public async Task Preview_counts_duplicates_blanks_existing_and_nothing_is_added_before_confirm()
    {
        var gw = new FakeGateway(); var vm = new ItemImportViewModel(gw);
        await vm.PreviewFileAsync("x.txt");
        vm.IsError.ShouldBeFalse(); vm.NewCount.ShouldBe(3);   // بلية, شمعة, فلتر زيت (header skipped)
        vm.PreviewText.ShouldContain("4 صنف مختلف"); vm.PreviewText.ShouldContain("1 سطر مكرر"); vm.PreviewText.ShouldContain("1 سطر فاضي"); vm.PreviewText.ShouldContain("1 صنف موجود");
        vm.Sample.ShouldBe(["بلية", "شمعة", "فلتر زيت"]);
        await vm.ConfirmImportCommand.ExecuteAsync(null);
        gw.Imported.ShouldBeNull(); vm.IsDone.ShouldBeFalse();
    }

    [Fact]
    public async Task Confirm_imports_and_reports_added_and_skipped_and_prices_note()
    {
        var gw = new FakeGateway(); var vm = new ItemImportViewModel(gw);
        await vm.PreviewFileAsync("x.txt");
        vm.AskConfirmCommand.Execute(null); vm.IsConfirming.ShouldBeTrue(); vm.Message.ShouldContain("3 صنف");
        await vm.ConfirmImportCommand.ExecuteAsync(null);
        gw.Imported.ShouldBe(["بلية", "شمعة", "فلتر زيت"]);
        vm.IsDone.ShouldBeTrue(); vm.IsError.ShouldBeFalse();
        vm.Message.ShouldContain("اتضاف 3 صنف وتخطّى 3"); vm.Message.ShouldContain("الأسعار لسه فاضية");
        await vm.ConfirmImportCommand.ExecuteAsync(null); gw.Imported!.Count.ShouldBe(3);   // no second import
    }

    [Fact]
    public async Task Cancel_adds_nothing()
    {
        var gw = new FakeGateway(); var vm = new ItemImportViewModel(gw);
        await vm.PreviewFileAsync("x.txt"); vm.AskConfirmCommand.Execute(null); vm.CancelConfirmCommand.Execute(null);
        vm.IsConfirming.ShouldBeFalse(); vm.Message.ShouldContain("ما اتضافش حاجة");
        await vm.ConfirmImportCommand.ExecuteAsync(null); gw.Imported.ShouldBeNull();
    }

    [Fact]
    public async Task Failures_say_nothing_was_added_and_name_the_support_contact_from_one_constant()
    {
        var gw = new FakeGateway { FailImport = new InvalidOperationException("boom") }; var vm = new ItemImportViewModel(gw);
        await vm.PreviewFileAsync("x.txt"); vm.AskConfirmCommand.Execute(null); await vm.ConfirmImportCommand.ExecuteAsync(null);
        vm.IsError.ShouldBeTrue(); vm.Message.ShouldContain("ما اتضافش حاجة"); vm.Message.ShouldContain(SupportContact.DefaultName); vm.Message.ShouldNotContain("boom"); vm.Message.ShouldNotContain("معتز");
        var bad = new ItemImportViewModel(new FakeGateway { FailRead = new DomainException("نوع الملف ده مش مدعوم.") });
        await bad.PreviewFileAsync("x.pdf"); bad.IsError.ShouldBeTrue(); bad.Message.ShouldContain("مش مدعوم");
    }

    [Fact]
    public async Task First_run_offer_appears_only_after_the_wizard_and_only_when_the_shop_is_empty()
    {
        var empty = new FakeGateway { Existing = [] };
        (await FirstRunImportOffer.ShouldOfferAsync(true, empty)).ShouldBeTrue();
        (await FirstRunImportOffer.ShouldOfferAsync(false, empty)).ShouldBeFalse();          // not the first run
        (await FirstRunImportOffer.ShouldOfferAsync(true, new FakeGateway())).ShouldBeFalse(); // shop already has items
        FirstRunImportOffer.Question.ShouldContain("أصناف");
    }
}
