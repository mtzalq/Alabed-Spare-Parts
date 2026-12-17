using Alabed.Application.Services;
using Alabed.Domain.Common;
using Shouldly;
using Xunit;

/// G54 / G55 / G57 extras on the synthetic sample file (independent of ImportSearchTests).
namespace Alabed.Infrastructure.Tests;

public class ImportG54ExtraTests
{
    static string[] Rows() => File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "sample-items.txt")).Skip(1).ToArray();

    [Fact] public void G54_special_chars_slash_plus_survive()
    {
        var names = ItemImporter.Import(Rows()).Items.Select(i => i.Name).ToList();
        names.ShouldContain(n => n.Contains('/')); names.ShouldContain(n => n.Contains('+')); names.ShouldContain(n => n.Contains("12/30"));
    }

    [Fact] public void G54_import_is_idempotent_and_keeps_first_occurrence_order()
    {
        var once = ItemImporter.Import(Rows()).Items.Select(i => i.Name).ToList();
        var twice = ItemImporter.Import(once).Items.Select(i => i.Name).ToList();
        twice.ShouldBe(once);
        once[0].ShouldBe(Rows()[0].Trim());
    }

    [Fact] public void G54_blank_rows_skipped_and_edges_trimmed()
    {
        var r = ItemImporter.Import(["name x", "", "   ", " name x "]);
        r.Items.Single().DuplicateCount.ShouldBe(2);
    }

    [Fact] public void G54_inner_double_spaces_are_cleaned()   // checklist: "تنظيف المسافات"; file has 8 rows with double spaces
    {
        var r = ItemImporter.Import(["كربرتير  200 هارلي", "كربرتير 200 هارلي"]);
        r.Items.Count.ShouldBe(1);                              // double and single space = same literal name after cleaning
        ItemImporter.Import(Rows()).Items.ShouldAllBe(i => !i.Name.Contains("  "));
    }

    [Fact] public void G55_word_order_and_part_number()
    {
        var ix = new ArabicSearchIndex(ItemImporter.Import(Rows()).Items.Select(i => i.Name));
        ix.Search("دايو بربريز").OrderBy(x => x).ShouldBe(ix.Search("بربريز دايو").OrderBy(x => x));
        ix.Search("30205").ShouldNotBeEmpty();
        ix.Search("أحمر").ShouldBe(ix.Search("احمر"));
        ix.Search("   ").ShouldBeEmpty();
        ix.Search("zzzzqqq").ShouldBeEmpty();
    }

    [Fact] public void G57_worst_search_under_100ms_on_2036_rows()
    {
        var ix = new ArabicSearchIndex(Rows());
        ix.Search("دايو");
        var worst = 0.0;
        foreach (var q in new[] { "بربريز دايو", "احمر", "30205", "بطاريه جافه 12/30", "ب", "دايو 3 احمر كامله", "رفرف هوجن" })
            for (var i = 0; i < 20; i++) { var sw = System.Diagnostics.Stopwatch.StartNew(); ix.Search(q); worst = Math.Max(worst, sw.Elapsed.TotalMilliseconds); }
        worst.ShouldBeLessThan(100, $"worst {worst:F1} ms");
    }
}
