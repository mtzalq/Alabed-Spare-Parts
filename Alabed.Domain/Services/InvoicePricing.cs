using Alabed.Domain.Common;

namespace Alabed.Domain.Services;

/// <summary>
/// Invoice math with the fixed order (DIS-03, D-14): price x quantity, minus line discount,
/// minus the line's share of the invoice discount. No tax step in this version.
/// Rounding at line level to the piastre (GEN-05), half away from zero.
/// </summary>
public static class InvoicePricing
{
    /// <summary>Computes a line: gross = price x qty (rounded), then line discount, capped at gross.</summary>
    public static (Money Gross, Money DiscountAmount, Money LineTotal) ComputeLine(
        Quantity quantity,
        Money unitPrice,
        DiscountKind discountKind,
        long discountValue)
    {
        if (quantity.IsNegative)
            throw new DomainException("Quantity cannot be negative.");

        if (unitPrice.IsNegative)
            throw new DomainException("Price cannot be negative.");

        var gross = unitPrice.Times(quantity);
        var discount = ComputeDiscount(gross, discountKind, discountValue);
        return (gross, discount, gross - discount);
    }

    /// <summary>Discount from a kind+value pair against a base amount, capped at the base.</summary>
    public static Money ComputeDiscount(Money baseAmount, DiscountKind kind, long value)
    {
        if (value < 0)
            throw new DomainException("Discount value cannot be negative.");

        var discount = kind switch
        {
            DiscountKind.None => Money.Zero,
            DiscountKind.Percentage => baseAmount.Percent(value),
            DiscountKind.Amount => Money.FromPiastres(value),
            _ => throw new DomainException($"Unknown discount kind: {kind}")
        };

        if (kind == DiscountKind.Percentage && value > 10_000)
            throw new DomainException("Discount percentage cannot exceed 100%.");

        return discount > baseAmount ? baseAmount : discount;
    }

    /// <summary>
    /// Distributes an invoice-level discount across lines proportionally to their totals
    /// (calculation only, never stored per line - v0.3 section 5.4). Largest remainder makes
    /// the shares sum exactly to the discount.
    /// </summary>
    public static IReadOnlyList<Money> DistributeInvoiceDiscount(
        Money invoiceDiscount,
        IReadOnlyList<Money> lineTotals)
    {
        var result = new Money[lineTotals.Count];
        var subtotal = lineTotals.Aggregate(Money.Zero, (a, b) => a + b);

        if (invoiceDiscount.IsZero || subtotal.IsZero || lineTotals.Count == 0)
            return result;

        // Exact fractional shares, then floor; distribute the remaining piastres to the largest remainders.
        var exact = new decimal[lineTotals.Count];
        var floored = new long[lineTotals.Count];
        long assigned = 0;

        for (var i = 0; i < lineTotals.Count; i++)
        {
            exact[i] = (decimal)invoiceDiscount.Piastres * lineTotals[i].Piastres / subtotal.Piastres;
            floored[i] = (long)Math.Floor(exact[i]);
            assigned += floored[i];
        }

        var remainder = invoiceDiscount.Piastres - assigned;
        var order = exact
            .Select((e, i) => (Remainder: e - floored[i], Index: i))
            .OrderByDescending(x => x.Remainder)
            .ToList();

        for (var k = 0; k < remainder; k++)
            floored[order[k].Index]++;

        for (var i = 0; i < result.Length; i++)
            result[i] = Money.FromPiastres(floored[i]);

        return result;
    }
}
