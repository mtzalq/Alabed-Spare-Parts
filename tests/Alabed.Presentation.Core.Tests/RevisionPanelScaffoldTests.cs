using Alabed.Presentation.Core.Revisions;
using Shouldly;
using Xunit;

/// <summary>Scaffold tests with fake data only. Nothing here touches the backend; the real contract adapter is not written yet.</summary>
public class RevisionPanelScaffoldTests
{
    private sealed class Fake : IRevisionSource
    {
        public List<RevisionRow> Rows = [new(0, "01/12/2026 09:00", ""), new(1, "02/12/2026 10:30", "غلط في السعر"), new(2, "03/12/2026 11:00", "العميل رجّع صنف")];
        public Func<int, RevisionDiff> Diffs = n => new RevisionDiff([], []);
        public bool FailList, FailDiff; public TaskCompletionSource<RevisionDiff>? Gate;
        public Task<IReadOnlyList<RevisionRow>> ListAsync(Guid id, CancellationToken ct = default) => FailList ? throw new InvalidOperationException() : Task.FromResult<IReadOnlyList<RevisionRow>>(Rows);
        public Task<RevisionDiff> DiffAsync(Guid id, int n, CancellationToken ct = default) => FailDiff ? throw new InvalidOperationException() : Gate is { } g ? g.Task : Task.FromResult(Diffs(n));
    }
    private static LineSnapshot L(string k, string p, decimal q, long price, decimal d = 0, long? total = null) => new(k, p, "قطعة", q, price, d, total ?? (long)(q * price * (100 - d) / 100));

    [Fact] public void Money_text_is_integer_piastres_with_two_places()
    { RevisionText.Money(12345).ShouldBe("123.45"); RevisionText.Money(5).ShouldBe("0.05"); RevisionText.Money(-250).ShouldBe("-2.50"); RevisionText.Money(0).ShouldBe("0.00"); }

    [Fact] public void Diff_marks_changed_added_removed_and_unchanged_lines_by_key_not_position()
    {
        var before = new[] { L("a", "فلتر زيت", 2, 5000), L("b", "شمعة", 4, 2000), L("c", "سير", 1, 9000) };
        var after = new[] { L("c", "سير", 1, 9000), L("a", "فلتر زيت", 3, 5000), L("d", "زيت", 1, 7000) };
        var d = RevisionDiffBuilder.Build([], before, after);
        d.Lines.Select(l => (l.Product, l.Kind)).ShouldBe([("سير", LineChangeKind.Unchanged), ("فلتر زيت", LineChangeKind.Changed), ("زيت", LineChangeKind.Added), ("شمعة", LineChangeKind.Removed)]);
        var changed = d.Lines.Single(l => l.Kind == LineChangeKind.Changed);
        changed.QuantityChanged.ShouldBeTrue(); changed.PriceChanged.ShouldBeFalse(); changed.OldQuantity.ShouldBe("2"); changed.NewQuantity.ShouldBe("3");
        d.Summary.ShouldBe("1 صنف معدّل، 1 صنف مضاف، 1 صنف محذوف");
    }

    [Fact] public void Same_product_on_two_lines_is_not_confused()
    {
        var before = new[] { L("1", "زيت", 1, 7000), L("2", "زيت", 1, 7000) };
        var after = new[] { L("1", "زيت", 1, 7000), L("2", "زيت", 2, 7000) };
        var d = RevisionDiffBuilder.Build([], before, after);
        d.Lines[0].Kind.ShouldBe(LineChangeKind.Unchanged); d.Lines[1].Kind.ShouldBe(LineChangeKind.Changed);
    }

    [Fact] public void Header_changes_are_only_the_ones_that_differ_and_no_change_says_so()
    {
        var d = RevisionDiffBuilder.Build([new("العميل", "أحمد", "أحمد"), new("الخصم", "0.00", "5.00"), new("الإجمالي", "100.00", "95.00")], [], []);
        d.ChangedHeader.Select(h => h.Label).ShouldBe(["الخصم", "الإجمالي"]);
        RevisionDiffBuilder.Build([new("العميل", "أحمد", "أحمد")], [L("a", "x", 1, 100)], [L("a", "x", 1, 100)]).Summary.ShouldBe("مفيش فرق عن النسخة اللي قبلها.");
    }

    [Fact] public async Task Panel_lists_revisions_selects_newest_and_loads_its_diff()
    {
        var f = new Fake { Diffs = n => new RevisionDiff([new("الإجمالي", "100.00", "90.00")], []) };
        var vm = new RevisionPanelViewModel(f); await vm.LoadAsync(Guid.NewGuid());
        vm.HasRevisions.ShouldBeTrue(); vm.Header.ShouldBe("سجل التعديلات (2)");
        vm.Selected!.Number.ShouldBe(2); await Task.Yield(); await Task.Delay(20);
        vm.HasDiff.ShouldBeTrue(); vm.Diff!.ChangedHeader.Count.ShouldBe(1);
        vm.Items[0].Title.ShouldBe("الفاتورة الأصلية"); vm.Items[1].Title.ShouldBe("تعديل رقم 1");
    }

    [Fact] public async Task Original_revision_has_no_diff_and_only_original_hides_the_panel()
    {
        var f = new Fake(); var vm = new RevisionPanelViewModel(f); await vm.LoadAsync(Guid.NewGuid()); await Task.Delay(20);
        vm.Selected = vm.Items[0]; await Task.Delay(20); vm.HasDiff.ShouldBeFalse();
        f.Rows = [new(0, "x", "")]; await vm.LoadAsync(Guid.NewGuid()); vm.HasRevisions.ShouldBeFalse();
    }

    [Fact] public async Task Failures_show_an_Arabic_message_and_never_throw()
    {
        var vm = new RevisionPanelViewModel(new Fake { FailList = true }); await vm.LoadAsync(Guid.NewGuid());
        vm.IsError.ShouldBeTrue(); vm.Message.ShouldContain("سجل التعديلات"); vm.Items.ShouldBeEmpty();
        var f = new Fake { FailDiff = true }; var vm2 = new RevisionPanelViewModel(f); await vm2.LoadAsync(Guid.NewGuid()); await Task.Delay(20);
        vm2.IsError.ShouldBeTrue(); vm2.Diff.ShouldBeNull();
    }

    [Fact] public async Task A_slow_diff_for_an_old_invoice_cannot_overwrite_the_new_one()
    {
        var f = new Fake { Gate = new() }; var vm = new RevisionPanelViewModel(f); await vm.LoadAsync(Guid.NewGuid());
        var stale = f.Gate; f.Gate = null; f.Diffs = n => new RevisionDiff([new("الخصم", "0", "9")], []);
        await vm.LoadAsync(Guid.NewGuid()); await Task.Delay(20);
        stale!.SetResult(new RevisionDiff([new("خطأ", "1", "2")], [])); await Task.Delay(20);
        vm.Diff!.Header[0].Label.ShouldBe("الخصم");
    }
}
