using Alabed.Printing;
using Shouldly;
using Xunit;

public class TafqeetExtraTests
{
    // Standard Arabic counted-noun rule: 3-10 plural; 11-99 singular accusative (جنيها); round hundreds/thousands and 100+ ending that way: singular genitive (جنيه).
    [Theory]
    [InlineData(10000, "فقط وقدره: مائة جنيه مصري لا غير")]
    [InlineData(100000, "فقط وقدره: ألف جنيه مصري لا غير")]
    [InlineData(210000, "فقط وقدره: ألفان ومائة جنيه مصري لا غير")]
    [InlineData(10300, "فقط وقدره: مائة وثلاثة جنيهات مصرية لا غير")]
    [InlineData(100300, "فقط وقدره: ألف وثلاثة جنيهات مصرية لا غير")]
    public void Counted_noun_form_follows_the_last_number_part(long piastres, string expected)
        => Tafqeet.Amount(piastres).ShouldBe(expected);

    [Theory]
    [InlineData(1100, "فقط وقدره: أحد عشر جنيها مصريا لا غير")]
    [InlineData(9900, "فقط وقدره: تسعة وتسعون جنيها مصريا لا غير")]
    [InlineData(15001, "فقط وقدره: مائة وخمسون جنيها مصريا وقرش واحد لا غير")]
    [InlineData(5, "فقط وقدره: خمسة قروش لا غير")]
    [InlineData(0, "فقط وقدره: صفر جنيه مصري لا غير")]
    public void Currently_correct_cases_stay_correct(long piastres, string expected)
        => Tafqeet.Amount(piastres).ShouldBe(expected);

    [Fact] public void Negative_amount_is_spoken_as_positive_and_large_amount_does_not_throw()
    {
        Tafqeet.Amount(-210000).ShouldBe(Tafqeet.Amount(210000));
        Tafqeet.Amount(99_999_999_999_99).ShouldNotBeNullOrWhiteSpace();
    }
}
