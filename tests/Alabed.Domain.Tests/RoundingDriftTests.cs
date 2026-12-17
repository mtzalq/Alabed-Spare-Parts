using Alabed.Domain.Common;
using Alabed.Domain.Services;
using Shouldly;
using Xunit;

namespace Alabed.Domain.Tests;

/// <summary>Reviewer #5: line-vs-invoice rounding drift. Line math rounds once to the piastre
/// (GEN-05, half away from zero), the invoice total is always the sum of rounded line totals,
/// and the invoice-discount distribution sums exactly (largest remainder).</summary>
public class RoundingDriftTests
{
    [Fact]
    public void Line_percentage_discount_rounds_once_and_the_invoice_is_the_sum_of_lines()
    {
        // 3 x 3.33 = 9.99; 33% of 999 piastres = 329.67 -> 330.
        var (gross, discount, lineTotal) = InvoicePricing.ComputeLine(
            Quantity.FromUnits(3m), Money.FromPounds(3.33m), DiscountKind.Percentage, 3300);
        gross.Piastres.ShouldBe(999);
        discount.Piastres.ShouldBe(330);
        lineTotal.Piastres.ShouldBe(669);
        (gross - discount).ShouldBe(lineTotal);
    }

    [Fact]
    public void Invoice_discount_distribution_sums_exactly_even_on_one_piastre_lines()
    {
        // 1 piastre of invoice discount over three 1-piastre lines: exactly one line takes it.
        var shares = InvoicePricing.DistributeInvoiceDiscount(
            Money.FromPiastres(1),
            [Money.FromPiastres(1), Money.FromPiastres(1), Money.FromPiastres(1)]);
        shares.Aggregate(Money.Zero, (a, b) => a + b).Piastres.ShouldBe(1);
        shares.Count(s => s.Piastres == 1).ShouldBe(1);
    }

    [Fact]
    public void Invoice_percentage_discount_and_distribution_never_drift_from_the_total()
    {
        // Subtotal 999 with 10% invoice discount: discount rounds once (100), shares sum to it.
        var lineTotals = new[] { 669L, 165L, 165L }.Select(Money.FromPiastres).ToList();
        var subtotal = lineTotals.Aggregate(Money.Zero, (a, b) => a + b);
        subtotal.Piastres.ShouldBe(999);

        var discount = InvoicePricing.ComputeDiscount(subtotal, DiscountKind.Percentage, 1000);
        discount.Piastres.ShouldBe(100);

        var shares = InvoicePricing.DistributeInvoiceDiscount(discount, lineTotals);
        shares.Aggregate(Money.Zero, (a, b) => a + b).ShouldBe(discount);
        shares.ShouldAllBe(s => s >= Money.Zero);
    }

    [Fact]
    public void Distribution_sums_exactly_across_a_sweep_of_amounts_and_line_shapes()
    {
        // Deterministic sweep: for many discount/line combinations the shares must sum
        // exactly to the discount and no share may exceed its line.
        var rng = new Random(42);
        for (var k = 0; k < 500; k++)
        {
            var lines = Enumerable.Range(0, rng.Next(1, 8))
                .Select(_ => Money.FromPiastres(rng.Next(0, 10_000)))
                .ToList();
            var subtotal = lines.Aggregate(Money.Zero, (a, b) => a + b);
            var discount = Money.FromPiastres(rng.Next(0, (int)Math.Max(subtotal.Piastres, 1)));

            var shares = InvoicePricing.DistributeInvoiceDiscount(discount, lines);
            shares.Aggregate(Money.Zero, (a, b) => a + b).ShouldBe(discount, $"case {k}");
            for (var i = 0; i < lines.Count; i++)
                shares[i].ShouldBeLessThanOrEqualTo(lines[i], $"case {k} line {i}");
        }
    }

    [Fact]
    public void Price_times_quantity_rounds_half_away_from_zero_consistently()
    {
        // 0.5 piastre ties go up, both for prices and quantities.
        Money.FromPiastres(1).Times(Quantity.FromUnits(0.5m)).Piastres.ShouldBe(1);   // 0.5 -> 1
        Money.FromPiastres(3).Times(Quantity.FromUnits(0.5m)).Piastres.ShouldBe(2);   // 1.5 -> 2
        Money.FromPiastres(2).Times(Quantity.FromUnits(1.5m)).Piastres.ShouldBe(3);   // 3.0 exact
        // Percent basis points round the same way.
        Money.FromPiastres(999).Percent(1000).Piastres.ShouldBe(100);                 // 99.9 -> 100
        Money.FromPiastres(995).Percent(1000).Piastres.ShouldBe(100);                 // 99.5 -> 100
    }

    [Fact]
    public void Recalculating_totals_is_idempotent()
    {
        var invoice = new Alabed.Domain.Entities.Invoices.SalesInvoice(
            new DateOnly(2026, 11, 27), null, null, null, null, null, DateTime.UtcNow);
        invoice.AddLine(Guid.NewGuid(), Guid.NewGuid(), "صنف",
            Quantity.FromUnits(3m), Quantity.FromUnits(3m), Money.FromPounds(3.33m),
            DiscountKind.Percentage, 3300, null, null);
        invoice.AddLine(Guid.NewGuid(), Guid.NewGuid(), "صنف٢",
            Quantity.FromUnits(1m), Quantity.FromUnits(1m), Money.FromPiastres(1),
            DiscountKind.None, 0, null, null);
        invoice.SetDiscount(DiscountKind.Percentage, 1000);

        var first = (invoice.Subtotal, invoice.DiscountAmount, invoice.Total);
        invoice.RecalculateTotals();
        invoice.RecalculateTotals();
        (invoice.Subtotal, invoice.DiscountAmount, invoice.Total).ShouldBe(first);
        invoice.Subtotal.ShouldBe(invoice.Lines.Aggregate(Money.Zero, (s, l) => s + l.LineTotal));
        invoice.Total.ShouldBe(invoice.Subtotal - invoice.DiscountAmount);
    }
}
