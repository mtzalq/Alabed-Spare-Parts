using System.Globalization;

namespace Alabed.Domain.Common;

/// <summary>
/// Quantity stored as integer thousandths (1 unit = 1000 thousandths) per PO-26.
/// Business rule unchanged: 3 decimal places (GEN-05).
/// </summary>
public readonly record struct Quantity : IComparable<Quantity>
{
    public const int ThousandthsPerUnit = 1000;

    public long Thousandths { get; }

    private Quantity(long thousandths) => Thousandths = thousandths;

    public static Quantity Zero => new(0);

    public static Quantity FromThousandths(long thousandths) => new(thousandths);

    /// <summary>Creates Quantity from a decimal value, rounded half away from zero to the thousandth.</summary>
    public static Quantity FromUnits(decimal units) =>
        new((long)Math.Round(units * ThousandthsPerUnit, 0, MidpointRounding.AwayFromZero));

    public decimal ToUnits() => Thousandths / (decimal)ThousandthsPerUnit;

    public static Quantity operator +(Quantity a, Quantity b) => new(a.Thousandths + b.Thousandths);

    public static Quantity operator -(Quantity a, Quantity b) => new(a.Thousandths - b.Thousandths);

    public static Quantity operator -(Quantity a) => new(-a.Thousandths);

    public static bool operator >(Quantity a, Quantity b) => a.Thousandths > b.Thousandths;
    public static bool operator <(Quantity a, Quantity b) => a.Thousandths < b.Thousandths;
    public static bool operator >=(Quantity a, Quantity b) => a.Thousandths >= b.Thousandths;
    public static bool operator <=(Quantity a, Quantity b) => a.Thousandths <= b.Thousandths;

    public int CompareTo(Quantity other) => Thousandths.CompareTo(other.Thousandths);

    public Quantity Abs() => new(Math.Abs(Thousandths));

    public bool IsZero => Thousandths == 0;
    public bool IsNegative => Thousandths < 0;
    public bool IsPositive => Thousandths > 0;

    /// <summary>Multiplies by a unit conversion factor (also stored in thousandths). Result stays in thousandths.</summary>
    public Quantity TimesFactor(Quantity conversionFactor)
    {
        var raw = (decimal)Thousandths * conversionFactor.Thousandths / ThousandthsPerUnit;
        return new Quantity((long)Math.Round(raw, 0, MidpointRounding.AwayFromZero));
    }

    public override string ToString() =>
        ToUnits().ToString("#,##0.###", CultureInfo.InvariantCulture);
}
