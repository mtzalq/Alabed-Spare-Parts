using System.Globalization;

namespace Alabed.Domain.Common;

/// <summary>
/// Money stored as integer piastres (1 EGP = 100 piastres) per PO-26.
/// Identical behavior on SQLite and SQL Server (no decimal-in-SQL problem).
/// All rounding is half away from zero at the piastre.
/// </summary>
public readonly record struct Money : IComparable<Money>
{
    public const int PiastresPerPound = 100;

    public long Piastres { get; }

    private Money(long piastres) => Piastres = piastres;

    public static Money Zero => new(0);

    public static Money FromPiastres(long piastres) => new(piastres);

    /// <summary>Creates Money from a decimal pounds value, rounding half away from zero to the piastre.</summary>
    public static Money FromPounds(decimal pounds) =>
        new((long)Math.Round(pounds * PiastresPerPound, 0, MidpointRounding.AwayFromZero));

    public decimal ToPounds() => Piastres / (decimal)PiastresPerPound;

    public static Money operator +(Money a, Money b) => new(a.Piastres + b.Piastres);

    public static Money operator -(Money a, Money b) => new(a.Piastres - b.Piastres);

    public static Money operator -(Money a) => new(-a.Piastres);

    public static bool operator >(Money a, Money b) => a.Piastres > b.Piastres;
    public static bool operator <(Money a, Money b) => a.Piastres < b.Piastres;
    public static bool operator >=(Money a, Money b) => a.Piastres >= b.Piastres;
    public static bool operator <=(Money a, Money b) => a.Piastres <= b.Piastres;

    public int CompareTo(Money other) => Piastres.CompareTo(other.Piastres);

    public Money Abs() => new(Math.Abs(Piastres));

    public bool IsZero => Piastres == 0;
    public bool IsNegative => Piastres < 0;
    public bool IsPositive => Piastres > 0;

    /// <summary>Unit price times quantity: piastres * thousandths / 1000, rounded half away from zero.</summary>
    public Money Times(Quantity quantity)
    {
        var raw = (decimal)Piastres * quantity.Thousandths / Quantity.ThousandthsPerUnit;
        return new Money((long)Math.Round(raw, 0, MidpointRounding.AwayFromZero));
    }

    /// <summary>Percentage of this amount. percentBasisPoints: 1 bp = 0.01%, so 1000 = 10%. Rounded half away from zero.</summary>
    public Money Percent(long percentBasisPoints)
    {
        var raw = (decimal)Piastres * percentBasisPoints / 10_000m;
        return new Money((long)Math.Round(raw, 0, MidpointRounding.AwayFromZero));
    }

    /// <summary>Weighted-average style division: total value / total quantity, rounded half away from zero.</summary>
    public static Money AverageOf(Money totalValue, Quantity totalQuantity)
    {
        if (totalQuantity.Thousandths == 0)
            return Zero;
        var raw = totalValue.Piastres * (decimal)Quantity.ThousandthsPerUnit / totalQuantity.Thousandths;
        return new Money((long)Math.Round(raw, 0, MidpointRounding.AwayFromZero));
    }

    public override string ToString() =>
        ToPounds().ToString("#,##0.00", CultureInfo.InvariantCulture);
}
