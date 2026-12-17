using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>Real SQLite: customer invoice brief (isolation, order, limit, date/time/count/total, no drafts or voided) and persisted received/change evidence.</summary>
public class CustomerBriefExtraTests
{
    private static Task<Guid> Make(ReturnPickerTests.Env e, Guid? customer, DateOnly date, TimeOnly? time, params (decimal Qty, decimal Price)[] lines) =>
        e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(date, customer, null, e.Warehouse, null, null,
            lines.Select(l => new InvoiceLineInput(e.Product, e.ProductUnit, l.Qty, l.Price)).ToList(), Time: time));

    [Fact]
    public async Task Brief_lists_only_that_customers_posted_invoices_newest_first_with_count_time_and_total()
    {
        await using var e = await ReturnPickerTests.Env.CreateAsync();
        var a1 = await Make(e, e.Customer, new DateOnly(2026, 11, 20), new TimeOnly(9, 5), (1m, 10m));
        var a2 = await Make(e, e.Customer, new DateOnly(2026, 11, 25), new TimeOnly(15, 45), (2m, 10m), (1m, 5m));
        var a3 = await Make(e, e.Customer, new DateOnly(2026, 11, 25), new TimeOnly(11, 0), (3m, 10m));
        var other = await Make(e, e.Customer2, new DateOnly(2026, 11, 26), new TimeOnly(10, 0), (9m, 10m));
        var draft = await Make(e, e.Customer, new DateOnly(2026, 11, 27), null, (1m, 1m));
        var voided = await Make(e, e.Customer, new DateOnly(2026, 11, 28), null, (1m, 7m));
        foreach (var id in new[] { a1, a2, a3, other, voided }) await e.Sales.PostAsync(id, new PostSalesOptions());
        await e.Sales.VoidAsync(voided, "غلط");

        var rows = await e.Sales.GetCustomerInvoiceBriefAsync(e.Customer);
        rows.Select(r => r.InvoiceId).ShouldNotContain(draft);
        rows.Select(r => r.InvoiceId).ShouldNotContain(voided);
        rows.Select(r => r.InvoiceId).ShouldNotContain(other);
        rows.Count.ShouldBe(3);
        rows[2].InvoiceId.ShouldBe(a1);                       // oldest last
        rows.Take(2).Select(r => r.InvoiceId).OrderBy(x => x).ShouldBe(new[] { a2, a3 }.OrderBy(x => x));
        var r2 = rows.Single(r => r.InvoiceId == a2);
        r2.Date.ShouldBe(new DateOnly(2026, 11, 25)); r2.Time.ShouldBe(new TimeOnly(15, 45));
        r2.ItemCount.ShouldBe(2); r2.Total.Piastres.ShouldBe(2500);
        var r1 = rows.Single(r => r.InvoiceId == a1);
        r1.Time.ShouldBe(new TimeOnly(9, 5)); r1.ItemCount.ShouldBe(1); r1.Total.Piastres.ShouldBe(1000);
        // same-day order, stated as the owner would expect to see it
        rows[0].InvoiceId.ShouldBe(a2, "on the same day the later time (15:45) comes first");
        (await e.Sales.GetCustomerInvoiceBriefAsync(e.Customer2)).Single().InvoiceId.ShouldBe(other);
    }

    [Fact]
    public async Task Brief_limit_keeps_the_newest_and_a_customer_with_no_invoices_gets_an_empty_list()
    {
        await using var e = await ReturnPickerTests.Env.CreateAsync();
        var ids = new List<Guid>();
        for (var d = 1; d <= 12; d++)
        {
            var id = await Make(e, e.Customer, new DateOnly(2026, 11, d), new TimeOnly(10, 0), (1m, 10m));
            await e.Sales.PostAsync(id, new PostSalesOptions()); ids.Add(id);
        }
        var top = await e.Sales.GetCustomerInvoiceBriefAsync(e.Customer, 10);
        top.Count.ShouldBe(10);
        top.Select(r => r.InvoiceId).ShouldBe(ids.AsEnumerable().Reverse().Take(10).ToList());   // days 12..3
        (await e.Sales.GetCustomerInvoiceBriefAsync(e.Customer, 3)).Count.ShouldBe(3);
        (await e.Sales.GetCustomerInvoiceBriefAsync(e.Customer, 0)).Count.ShouldBe(1);           // take is clamped to 1
        (await e.Sales.GetCustomerInvoiceBriefAsync(e.Customer2)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Posted_invoice_keeps_received_and_change_as_persisted_evidence_and_credit_sales_keep_none()
    {
        await using var e = await ReturnPickerTests.Env.CreateAsync();
        var cash = await e.PostSale(3m, 30m, received: 100m);        // total 90, received 100 -> change 10
        var credit = await e.PostSale(1m, 40m);                      // nothing received
        e.Ctx.ChangeTracker.Clear();
        var c = await e.Ctx.SalesInvoices.SingleAsync(i => i.Id == cash);
        c.Total.Piastres.ShouldBe(9000);
        c.PaidAmount.Piastres.ShouldBe(9000);
        c.ReceivedAmount!.Value.Piastres.ShouldBe(10000);
        c.ChangeGiven!.Value.Piastres.ShouldBe(1000);
        var k = await e.Ctx.SalesInvoices.SingleAsync(i => i.Id == credit);
        k.PaidAmount.Piastres.ShouldBe(0);
        k.ReceivedAmount.ShouldBeNull();
        k.ChangeGiven.ShouldBeNull();
    }
}
