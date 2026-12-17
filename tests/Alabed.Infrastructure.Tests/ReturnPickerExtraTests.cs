using Alabed.Application;
using Alabed.Domain.Common;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// Tester extras for the return picker (DEF-141, F7).
public class ReturnPickerExtraTests
{
    static async Task<Guid> FirstLine(ReturnPickerTests.Env e, Guid inv) =>
        (await new SalesInvoiceRepository(e.Ctx).GetWithLinesAsync(inv))!.Lines.Single().Id;

    [Fact]
    public async Task Fully_returned_newest_invoices_do_not_hide_older_returnable_ones_when_take_is_small()
    {
        await using var e = await ReturnPickerTests.Env.CreateAsync();
        var older = await e.PostSale(1m, 10m);
        var n1 = await e.PostSale(1m, 10m);
        var n2 = await e.PostSale(1m, 10m);
        await e.PostSalesReturn(n1, await FirstLine(e, n1), 1m);
        await e.PostSalesReturn(n2, await FirstLine(e, n2), 1m);
        var rows = await e.SalesReturns.ListReturnableInvoicesAsync(take: 2);
        // the one still-returnable invoice must be listed even though two newer ones are fully returned
        rows.Select(r => r.InvoiceId).ShouldContain(older);
    }

    [Fact]
    public async Task Draft_return_does_not_reduce_remaining_and_voided_invoice_is_not_listed()
    {
        await using var e = await ReturnPickerTests.Env.CreateAsync();
        var inv = await e.PostSale(4m, 10m);
        var line = await FirstLine(e, inv);
        await e.SalesReturns.CreateDraftAsync(new CreateSalesReturnInput(
            new DateOnly(2026, 11, 29), e.Customer, e.Warehouse, inv, null,
            [new SalesReturnLineInput(line, e.Product, e.ProductUnit, 3m, null)]));
        (await e.SalesReturns.GetReturnableLinesAsync(inv)).Single().RemainingBase.ToUnits().ShouldBe(4m);
        await e.Sales.VoidAsync(inv, "خطأ");
        (await e.SalesReturns.ListReturnableInvoicesAsync()).ShouldBeEmpty();
        await Should.ThrowAsync<DomainException>(() => e.SalesReturns.GetReturnableLinesAsync(inv));
    }

    [Fact]
    public async Task Picker_rows_carry_number_date_customer_total_and_filter_by_customer()
    {
        await using var e = await ReturnPickerTests.Env.CreateAsync();
        var a = await e.PostSale(2m, 12.5m, e.Customer);
        var b = await e.PostSale(1m, 7m, e.Customer2);
        var rows = await e.SalesReturns.ListReturnableInvoicesAsync(e.Customer2);
        rows.Count.ShouldBe(1);
        rows[0].InvoiceId.ShouldBe(b);
        rows[0].PartyName.ShouldBe("عميل ثاني");
        rows[0].Total.Piastres.ShouldBe(700);
        rows[0].Number.ShouldNotBeNullOrWhiteSpace();
        rows[0].Date.ShouldBe(new DateOnly(2026, 11, 29));
        (await e.SalesReturns.ListReturnableInvoicesAsync(e.Customer))[0].Total.Piastres.ShouldBe(2500);
    }
}
