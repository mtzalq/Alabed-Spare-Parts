using Microsoft.EntityFrameworkCore;
using Alabed.Application.Services;
using Alabed.Application;
using Alabed.Domain.Common;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// SAL-16 double-scan merge and SAL-15 default cash customer, against real SQLite.
public class QuickSaleHelpersTests
{
    [Fact]
    public async Task Second_scan_of_same_item_merges_into_one_line()
    {
        await using var env = await SalesPostingTests.Env.CreateAsync();
        var invoiceId = await env.Draft(1m, 25m);

        var lineId = await env.Sales.AddOrIncrementLineAsync(invoiceId,
            new InvoiceLineInput(env.Product, env.ProductUnit, 2m, 25m));

        var invoice = await env.Ctx.SalesInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == invoiceId);
        invoice.Lines.Count.ShouldBe(1);
        invoice.Lines.Single().Id.ShouldBe(lineId);
        invoice.Lines.Single().Quantity.Thousandths.ShouldBe(3000); // 1 + 2
        invoice.Total.Piastres.ShouldBe(7500); // 3 x 25.00
    }

    [Fact]
    public async Task Scan_does_not_merge_into_a_discounted_or_differently_priced_line()
    {
        await using var env = await SalesPostingTests.Env.CreateAsync();
        var invoiceId = await env.Draft(1m, 25m);

        // different price -> new line
        await env.Sales.AddOrIncrementLineAsync(invoiceId,
            new InvoiceLineInput(env.Product, env.ProductUnit, 1m, 30m));
        // discounted -> new line
        await env.Sales.AddOrIncrementLineAsync(invoiceId,
            new InvoiceLineInput(env.Product, env.ProductUnit, 1m, 25m, DiscountKind.Percentage, 10m));

        var invoice = await env.Ctx.SalesInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == invoiceId);
        invoice.Lines.Count.ShouldBe(3);
    }

    [Fact]
    public async Task Cash_customer_is_found_or_created_once()
    {
        await using var env = await SalesPostingTests.Env.CreateAsync();

        var id1 = await env.Catalog.GetOrCreateCashCustomerAsync();
        var id2 = await env.Catalog.GetOrCreateCashCustomerAsync();

        id1.ShouldBe(id2);
        var party = await env.Ctx.Parties.SingleAsync(p => p.Id == id1);
        party.Name.ShouldBe(CatalogService.CashCustomerName);
        party.Type.ShouldBe(PartyType.Customer);
    }
}
