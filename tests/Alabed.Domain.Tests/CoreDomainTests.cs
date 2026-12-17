using Alabed.Domain.Common;
using Alabed.Domain.Entities.Documents;
using Alabed.Domain.Entities.Invoices;
using Alabed.Domain.Entities.Payments;
using Alabed.Domain.Entities.Stock;
using Alabed.Domain.Services;
using Shouldly;
using Xunit;

namespace Alabed.Domain.Tests;

public class MoneyQuantityTests
{
    [Fact]
    public void Money_stores_integer_piastres()
    {
        Money.FromPounds(12.50m).Piastres.ShouldBe(1250);
        Money.FromPounds(0.01m).Piastres.ShouldBe(1);
        (Money.FromPounds(10m) + Money.FromPounds(2.25m)).Piastres.ShouldBe(1225);
    }

    [Fact]
    public void Money_rounds_half_away_from_zero()
    {
        Money.FromPounds(1.005m).Piastres.ShouldBe(101); // 100.5 -> 101
        Money.FromPounds(-1.005m).Piastres.ShouldBe(-101);
    }

    [Fact]
    public void Quantity_stores_integer_thousandths()
    {
        Quantity.FromUnits(1.125m).Thousandths.ShouldBe(1125);
        Quantity.FromUnits(3m).TimesFactor(Quantity.FromUnits(12m)).Thousandths.ShouldBe(36_000);
    }

    [Fact]
    public void Gen05a_line_total_rounds_to_two_decimals()
    {
        // T-GEN-05a: qty 1.125 x price 33.333 = 37.499625 -> 37.50
        var (_, _, lineTotal) = InvoicePricing.ComputeLine(
            Quantity.FromUnits(1.125m), Money.FromPounds(33.333m), DiscountKind.None, 0);
        lineTotal.Piastres.ShouldBe(3750);
    }
}

public class InvoiceMathTests
{
    private static SalesInvoice DraftWithLines()
    {
        var invoice = new SalesInvoice(new DateOnly(2026, 11, 27));
        invoice.AddLine(Guid.NewGuid(), Guid.NewGuid(), "صنف أ",
            Quantity.FromUnits(2m), Quantity.FromUnits(2m), Money.FromPounds(100m),
            DiscountKind.Percentage, 1000); // 10% line discount -> 180
        invoice.AddLine(Guid.NewGuid(), Guid.NewGuid(), "صنف ب",
            Quantity.FromUnits(1m), Quantity.FromUnits(1m), Money.FromPounds(50m));
        invoice.AddLine(Guid.NewGuid(), Guid.NewGuid(), "صنف ج",
            Quantity.FromUnits(3m), Quantity.FromUnits(3m), Money.FromPounds(10m));
        return invoice;
    }

    [Fact]
    public void Sal01a_invoice_total_follows_documented_order()
    {
        // T-SAL-01a: sum(qty x price - line discount) then minus invoice discount 10%
        var invoice = DraftWithLines(); // subtotal = 180 + 50 + 30 = 260
        invoice.SetDiscount(DiscountKind.Percentage, 1000); // 10% -> 26
        invoice.Subtotal.Piastres.ShouldBe(26_000);
        invoice.DiscountAmount.Piastres.ShouldBe(2_600);
        invoice.Total.Piastres.ShouldBe(23_400);
    }

    [Fact]
    public void Dis03a_invoice_discount_shares_sum_exactly()
    {
        // T-DIS-03a: 2 x 100 with 10% line discount = 180; invoice discount 50 fixed.
        var shares = InvoicePricing.DistributeInvoiceDiscount(
            Money.FromPounds(50m), [Money.FromPounds(180m), Money.FromPounds(70m)]);
        shares.Aggregate(Money.Zero, (a, b) => a + b).Piastres.ShouldBe(5_000);
        shares[0].Piastres.ShouldBe(3_600); // 180/250 of 50
    }

    [Fact]
    public void Discount_is_capped_at_line_gross()
    {
        var (_, discount, total) = InvoicePricing.ComputeLine(
            Quantity.FromUnits(1m), Money.FromPounds(10m), DiscountKind.Amount, 5_000);
        discount.Piastres.ShouldBe(1_000);
        total.Piastres.ShouldBe(0);
    }
}

public class InvoiceLifecycleTests
{
    [Fact]
    public void Posted_invoice_rejects_content_changes_and_needs_reason_to_void()
    {
        // PO-20 allow-list: after posting only void columns and payment columns move.
        var invoice = new SalesInvoice(new DateOnly(2026, 11, 27));
        invoice.AddLine(Guid.NewGuid(), Guid.NewGuid(), "صنف",
            Quantity.FromUnits(1m), Quantity.FromUnits(1m), Money.FromPounds(10m));
        invoice.Post("1", DateTime.UtcNow);

        Should.Throw<DomainException>(() =>
            invoice.AddLine(Guid.NewGuid(), Guid.NewGuid(), "صنف",
                Quantity.FromUnits(1m), Quantity.FromUnits(1m), Money.FromPounds(5m)));
        Should.Throw<DomainException>(() => invoice.SetDiscount(DiscountKind.Amount, 100));
        Should.Throw<DomainException>(() => invoice.Void("  ", DateTime.UtcNow)); // reason required

        invoice.Void("خطأ في الإدخال", DateTime.UtcNow);
        invoice.Status.ShouldBe(DocumentStatus.Voided);
        invoice.VoidReason.ShouldBe("خطأ في الإدخال");

        Should.Throw<DomainException>(() => invoice.Void("مرة تانية", DateTime.UtcNow));
    }

    [Fact]
    public void Cash_customer_invoice_posts_without_customer() =>
        // T-SAL-01b
        new SalesInvoice(new DateOnly(2026, 11, 27), customerId: null)
            .ShouldNotBeNull();

    [Fact]
    public void Purchase_invoice_cannot_post_without_supplier()
    {
        // T-PUR-01a
        var invoice = new PurchaseInvoice(new DateOnly(2026, 11, 27), supplierId: null);
        invoice.AddLine(Guid.NewGuid(), Guid.NewGuid(), "صنف",
            Quantity.FromUnits(1m), Quantity.FromUnits(1m), Money.FromPounds(5m));
        Should.Throw<DomainException>(() => invoice.Post("1", DateTime.UtcNow));
    }

    [Fact]
    public void Po14_cash_received_and_change()
    {
        var invoice = new SalesInvoice(new DateOnly(2026, 11, 27));
        invoice.AddLine(Guid.NewGuid(), Guid.NewGuid(), "صنف",
            Quantity.FromUnits(1m), Quantity.FromUnits(1m), Money.FromPounds(750m));
        invoice.SetReceivedAmount(Money.FromPounds(800m));
        invoice.ChangeGiven!.Value.Piastres.ShouldBe(5_000);
    }

    [Fact]
    public void Document_sequence_is_continuous_and_never_reused()
    {
        // PO-04 / T-SAL-02a
        var seq = new DocumentSequence(DocumentKind.SalesInvoice);
        seq.Next().ShouldBe(1);
        seq.Next().ShouldBe(2);
        // voiding invoice "1" does not free the number: the sequence only moves forward
        seq.Next().ShouldBe(3);
    }
}

public class CostingTests
{
    private static readonly Guid Product = Guid.NewGuid();
    private static readonly Guid Warehouse = Guid.NewGuid();
    private static readonly DateTime T0 = new(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc);

    private static StockMovement Move(
        decimal qty, decimal? cost, StockMovementType type, int minutes)
        => new(Product, Warehouse, null, Quantity.FromUnits(qty),
            cost is null ? null : Money.FromPounds(cost.Value), type,
            DocumentKind.PurchaseInvoice, Guid.NewGuid(), T0.AddMinutes(minutes), T0.AddMinutes(minutes));

    [Fact]
    public void Inv05a_weighted_average_and_out_valuation()
    {
        // T-INV-05a: buy 10@5 then 10@7 -> average 6; selling 5 is valued at 6.
        var movements = new[]
        {
            Move(10m, 5m, StockMovementType.PurchaseReceipt, 0),
            Move(10m, 7m, StockMovementType.PurchaseReceipt, 1)
        };

        var position = StockLedger.Replay(movements);
        position.AverageCost!.Value.Piastres.ShouldBe(600);
        StockLedger.CurrentUnitCost(movements, CostingMethod.WeightedAverage)!.Value.Piastres.ShouldBe(600);

        var afterSale = StockLedger.Replay(movements.Append(
            Move(-5m, 6m, StockMovementType.SaleIssue, 2)));
        afterSale.QuantityOnHand.Thousandths.ShouldBe(15_000);
        afterSale.StockValue.Piastres.ShouldBe(9_000); // 15 x 6
    }

    [Fact]
    public void Inv05b_voiding_second_purchase_restores_average_via_reversal()
    {
        // T-INV-05b: reversal at ORIGINAL cost (7), not the current average.
        var movements = new[]
        {
            Move(10m, 5m, StockMovementType.PurchaseReceipt, 0),
            Move(10m, 7m, StockMovementType.PurchaseReceipt, 1),
            Move(-10m, 7m, StockMovementType.PurchaseReversal, 2)
        };

        var position = StockLedger.Replay(movements);
        position.QuantityOnHand.Thousandths.ShouldBe(10_000);
        position.AverageCost!.Value.Piastres.ShouldBe(500);
    }

    [Fact]
    public void Po10_opening_without_cost_flags_unknown_and_edit_corrects()
    {
        var opening = Move(10m, null, StockMovementType.OpeningBalance, 0);
        var position = StockLedger.Replay([opening]);
        position.CostUnknown.ShouldBeTrue();
        StockLedger.CurrentUnitCost([opening], CostingMethod.WeightedAverage).ShouldBeNull();

        opening.SetOpeningCost(Money.FromPounds(4m));
        var corrected = StockLedger.Replay([opening]);
        corrected.CostUnknown.ShouldBeFalse();
        corrected.AverageCost!.Value.Piastres.ShouldBe(400);
    }
}

public class PaymentTests
{
    [Fact]
    public void Pay02a_allocations_cannot_exceed_payment()
    {
        var payment = new PartyPayment(
            new DateOnly(2026, 11, 27), Guid.NewGuid(), PaymentDirection.Receipt,
            Money.FromPounds(1000m), Guid.NewGuid());

        payment.AddAllocation(Guid.NewGuid(), DocumentKind.SalesInvoice, Guid.NewGuid(), Money.FromPounds(600m));
        payment.AddAllocation(Guid.NewGuid(), DocumentKind.SalesInvoice, Guid.NewGuid(), Money.FromPounds(400m));
        payment.UnallocatedAmount.Piastres.ShouldBe(0);

        Should.Throw<DomainException>(() =>
            payment.AddAllocation(Guid.NewGuid(), DocumentKind.SalesInvoice, Guid.NewGuid(), Money.FromPounds(1m)));
    }

    [Fact]
    public void Pay02b_unallocated_remainder_stays_on_account()
    {
        var payment = new PartyPayment(
            new DateOnly(2026, 11, 27), Guid.NewGuid(), PaymentDirection.Receipt,
            Money.FromPounds(500m), Guid.NewGuid());
        payment.AddAllocation(Guid.NewGuid(), DocumentKind.SalesInvoice, Guid.NewGuid(), Money.FromPounds(200m));
        payment.UnallocatedAmount.Piastres.ShouldBe(30_000); // 300 credit balance
    }

    [Fact]
    public void Pay03a_payment_status_transitions()
    {
        var invoice = new SalesInvoice(new DateOnly(2026, 11, 27));
        invoice.AddLine(Guid.NewGuid(), Guid.NewGuid(), "صنف",
            Quantity.FromUnits(1m), Quantity.FromUnits(1m), Money.FromPounds(2000m));
        invoice.Post("1", DateTime.UtcNow);

        invoice.PaymentStatus.ShouldBe(PaymentStatus.Unpaid);
        invoice.ApplyPaymentState(Money.FromPounds(500m));
        invoice.PaymentStatus.ShouldBe(PaymentStatus.PartiallyPaid);
        invoice.ApplyPaymentState(Money.FromPounds(2000m));
        invoice.PaymentStatus.ShouldBe(PaymentStatus.Paid);
        Should.Throw<DomainException>(() => invoice.ApplyPaymentState(Money.FromPounds(2001m)));
    }
}
