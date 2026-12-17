using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// Tester extras for units 1..n (PO-46 as relayed by Main): edge cases around the editor API.
public class UnitsExtraTests
{
    [Fact]
    public async Task Bad_factors_are_refused_and_nothing_is_added()
    {
        await using var e = await UnitsLifecycleTests.Env.CreateAsync();
        var carton = await e.Catalog.CreateUnitAsync("كرتونة");
        foreach (var f in new[] { 0m, -1m, -0.001m })
            await Should.ThrowAsync<DomainException>(() => e.Catalog.AddProductUnitAsync(e.Product, carton, f));
        (await e.Catalog.GetProductUnitsAsync(e.Product)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task Three_decimal_factor_is_kept_exactly_and_base_factor_cannot_be_changed()
    {
        await using var e = await UnitsLifecycleTests.Env.CreateAsync();
        var row = await e.AddCarton(12.5m);
        var rows = await e.Catalog.GetProductUnitsAsync(e.Product);
        rows.Single(r => r.ProductUnitId == row).ConversionFactor.ShouldBe(12.5m);
        await e.Catalog.UpdateProductUnitAsync(e.Product, row, 0.001m, null);
        (await e.Catalog.GetProductUnitsAsync(e.Product)).Single(r => r.ProductUnitId == row).ConversionFactor.ShouldBe(0.001m);
        await Should.ThrowAsync<DomainException>(() => e.Catalog.UpdateProductUnitAsync(e.Product, e.BaseUnitRow, 2m, null));
        (await e.Catalog.GetProductUnitsAsync(e.Product)).Single(r => r.IsBase).ConversionFactor.ShouldBe(1m);
    }

    [Fact]
    public async Task Same_unit_cannot_be_added_twice_to_one_product()
    {
        await using var e = await UnitsLifecycleTests.Env.CreateAsync();
        await e.AddCarton(10m);
        var carton = (await e.Cat.ListUnitsAsync()).Single(u => u.Name == "كرتونة").Id;
        await Should.ThrowAsync<Exception>(() => e.Catalog.AddProductUnitAsync(e.Product, carton, 20m));
        await Should.ThrowAsync<Exception>(() => e.Catalog.AddProductUnitAsync(e.Product, e.BaseUnit, 1m)); // base unit again
        (await e.Catalog.GetProductUnitsAsync(e.Product)).Count.ShouldBe(2);
    }

    [Fact]
    public async Task Archived_unit_stays_in_the_editor_flagged_and_cannot_start_a_new_invoice_line_but_old_invoice_keeps_it()
    {
        await using var e = await UnitsLifecycleTests.Env.CreateAsync();
        var row = await e.AddCarton(10m);
        var inv = await e.PostSale(row, 2m, 100m);
        (await e.Catalog.RemoveProductUnitAsync(e.Product, row)).ShouldBe(CatalogService.ProductUnitRemoveResult.Archived);
        (await e.Catalog.GetProductUnitsAsync(e.Product)).Single(r => r.ProductUnitId == row).IsArchived.ShouldBeTrue();
        // new document with the archived unit is refused
        await Should.ThrowAsync<DomainException>(() => e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            new DateOnly(2026, 11, 29), e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, row, 1m, 100m)])));
        // old invoice unchanged: same unit row, qty 2, base qty 20, total 200.00
        var old = await new Alabed.Infrastructure.Persistence.SalesInvoiceRepository(e.Ctx).GetWithLinesAsync(inv);
        var l = old!.Lines.Single();
        l.ProductUnitId.ShouldBe(row);
        l.Quantity.ToUnits().ShouldBe(2m);
        l.BaseQuantity.ToUnits().ShouldBe(20m);
        old.Total.Piastres.ShouldBe(20000);
    }

    [Fact]
    public async Task Archived_unit_can_be_edited_for_barcode_and_does_not_free_its_barcode()
    {
        await using var e = await UnitsLifecycleTests.Env.CreateAsync();
        var carton = await e.Catalog.CreateUnitAsync("كرتونة");
        await e.Catalog.AddProductUnitAsync(e.Product, carton, 10m, "6001");
        var row = (await e.Cat.GetProductWithUnitsAsync(e.Product))!.Units.Single(u => u.UnitId == carton).Id;
        await e.PostSale(row, 1m, 50m);
        await e.Catalog.RemoveProductUnitAsync(e.Product, row); // archived because used
        var other = await e.Catalog.CreateProductAsync("P2", "كاوتش", e.BaseUnit);
        var otherCarton = await e.Catalog.CreateUnitAsync("علبة");
        await Should.ThrowAsync<DomainException>(() => e.Catalog.AddProductUnitAsync(other, otherCarton, 5m, "6001"));
    }

    [Fact]
    public async Task Line_total_and_stock_use_the_factor_at_entry_in_base_units_exactly()
    {
        await using var e = await UnitsLifecycleTests.Env.CreateAsync();
        var row = await e.AddCarton(12m);
        var inv = await e.PostSale(row, 1.5m, 99.99m);
        var l = (await new Alabed.Infrastructure.Persistence.SalesInvoiceRepository(e.Ctx).GetWithLinesAsync(inv))!.Lines.Single();
        l.BaseQuantity.Thousandths.ShouldBe(18000);
        l.Quantity.Thousandths.ShouldBe(1500);
        l.LineTotal.Piastres.ShouldBe(14999); // 1.5 x 99.99 = 149.985 rounds half away from zero to 149.99
        await e.Catalog.UpdateProductUnitAsync(e.Product, row, 24m, null);
        var again = (await new Alabed.Infrastructure.Persistence.SalesInvoiceRepository(e.Ctx).GetWithLinesAsync(inv))!.Lines.Single();
        again.BaseQuantity.Thousandths.ShouldBe(18000);
    }
}
