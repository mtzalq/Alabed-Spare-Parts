using Alabed.Domain.Common;
using Shouldly;
using Xunit;

namespace Alabed.Domain.Tests;

public class ArabicNormalizerTests
{
    // T-SAL-19a: tolerant matching examples from the spec.
    [Theory]
    [InlineData("ابريق", "إبريق")]
    [InlineData("زجاجه", "زجاجة")]
    [InlineData("امامي", "أمامي")]
    [InlineData("بطاريه", "بطارية")]
    [InlineData("بليه", "بلية")]
    [InlineData("احمر", "أحمر")]
    public void Tolerant_pairs_are_equivalent(string a, string b) =>
        ArabicNormalizer.Equivalent(a, b).ShouldBeTrue();

    [Fact]
    public void Diacritics_and_tatweel_are_stripped() =>
        ArabicNormalizer.Normalize("مُسَـامير").ShouldBe("مسامير");

    [Fact]
    public void Different_words_stay_different() =>
        ArabicNormalizer.Equivalent("طرمبة", "فلتر").ShouldBeFalse();

    [Fact]
    public void Null_and_blank_normalize_to_empty()
    {
        ArabicNormalizer.Normalize(null).ShouldBeEmpty();
        ArabicNormalizer.Normalize("   ").ShouldBeEmpty();
    }

    [Fact]
    public void Whitespace_is_collapsed() =>
        ArabicNormalizer.Normalize("  فلتر   زيت  ").ShouldBe(ArabicNormalizer.Normalize("فلتر زيت"));
}
