// Drop into tests/Alabed.Domain.Tests. NOT compiled by me (no dotnet in my sandbox): please run.
using Alabed.Domain.Common; using Shouldly; using Xunit;
namespace Alabed.Domain.Tests;
public class MoneyEntryTests
{
    [Theory]
    [InlineData("33.333", 3333)] [InlineData("33.335", 3334)] [InlineData("33.3349", 3333)]
    [InlineData("-0.005", -1)]   [InlineData("12.5", 1250)]
    public void Price_with_extra_decimals_rounds_half_away_from_zero(string text, long piastres)
        => Money.FromPounds(decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture)).Piastres.ShouldBe(piastres);

    [Fact] public void Line_total_1_125_x_33_333_is_37_50()
        => Money.FromPounds(33.333m).Times(Quantity.FromUnits(1.125m)).Piastres.ShouldBe(3750);

    [Fact] public void Half_piastre_line_rounds_up()
        => Money.FromPiastres(1).Times(Quantity.FromThousandths(500)).Piastres.ShouldBe(1);

    [Fact] public void Change_due_example_750_paid_1000()
        => (Money.FromPounds(1000) - Money.FromPounds(750)).Piastres.ShouldBe(25000);
}
