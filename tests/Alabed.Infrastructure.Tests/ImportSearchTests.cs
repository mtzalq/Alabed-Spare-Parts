using Alabed.Application.Services;
using Alabed.Domain.Common;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>
/// MD-08/PO-45 import + SAL-19 search against the synthetic sample file (2036 rows).
/// The file ships as sample-items.txt next to the test assembly (see csproj).
/// </summary>
public class ImportSearchTests
{
    private static string[] Rows() =>
        File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "sample-items.txt")).Skip(1).ToArray();

    [Fact]
    public void Rows_are_2036() => Rows().Length.ShouldBe(2036);

    [Fact]
    public void T_MD_08a_import_merges_verbatim_duplicates_to_1083_with_438_repeated_names()
    {
        var result = ItemImporter.Import(Rows());

        result.Items.Count.ShouldBe(1083);
        result.Items.Count(i => i.DuplicateCount > 1).ShouldBe(438);
        result.Items.Sum(i => i.DuplicateCount).ShouldBe(2036); // no row is lost

        // On this file every duplicate is verbatim: normalization finds no extra pairs,
        // so the duplicates-review screen gets zero suggestions for this import.
        result.Suggestions.ShouldBeEmpty();
    }

    [Fact]
    public void Near_spellings_are_suggestions_never_auto_merged()
    {
        var result = ItemImporter.Import(["إبريق", "ابريق", "زجاجة"]);

        result.Items.Count.ShouldBe(3); // both spellings kept until the user confirms
        var suggestion = result.Suggestions.ShouldHaveSingleItem();
        suggestion.Keep.ShouldBe("إبريق");
        suggestion.Candidate.ShouldBe("ابريق");
    }

    [Fact]
    public void T_SAL_19b_tolerant_search_finds_sample_items()
    {
        var index = new ArabicSearchIndex(Rows());

        index.Search("بطاريه").ShouldContain(m => m.Contains("بطارية"));
        index.Search("امامي").ShouldContain(m => m.Contains("امامي"));
        index.Search("بليه").ShouldContain(m => m.Contains("بلية"));
        index.Search("بربريز دايو").ShouldNotBeEmpty();
    }

    [Fact]
    public void Search_is_fast_enough_for_typing()
    {
        var index = new ArabicSearchIndex(Rows());
        index.Search("بطارية"); // warm-up
        var sw = System.Diagnostics.Stopwatch.StartNew();
        index.Search("بربريز دايو");
        sw.Stop();
        sw.ElapsedMilliseconds.ShouldBeLessThan(100);
    }
}
