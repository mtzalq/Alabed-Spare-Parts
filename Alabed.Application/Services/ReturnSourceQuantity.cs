using Alabed.Domain.Common;
namespace Alabed.Application.Services;

/// <summary>Linked returns use the sold/bought unit, never today's catalog conversion.</summary>
internal static class ReturnSourceQuantity
{
    public static Quantity Factor(Quantity sourceQuantity, Quantity sourceBase, Quantity? snapshot)
    {
        if (snapshot is { } factor) return factor;
        if (sourceQuantity.Thousandths <= 0) throw new DomainException("كمية سطر الفاتورة الأصلية غير صالحة.");
        return Quantity.FromThousandths((long)Math.Round(sourceBase.Thousandths * 1000m / sourceQuantity.Thousandths,
            0,MidpointRounding.AwayFromZero));
    }
    public static Quantity Base(Quantity quantity, Quantity sourceQuantity, Quantity sourceBase, Quantity? snapshot)
    {
        if (snapshot is { } factor) return quantity.TimesFactor(factor);
        if (sourceQuantity.Thousandths <= 0) throw new DomainException("كمية سطر الفاتورة الأصلية غير صالحة.");
        return Quantity.FromThousandths((long)Math.Round(quantity.Thousandths * (decimal)sourceBase.Thousandths / sourceQuantity.Thousandths,
            0,MidpointRounding.AwayFromZero));
    }
}
