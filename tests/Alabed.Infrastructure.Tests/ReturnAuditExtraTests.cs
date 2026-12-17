using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Returns;
using Alabed.Domain.Entities.Stock;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>Existing-flow audit of sales returns (schema 14): customer match, unit factor changed after the sale, cost taken per source line.</summary>
public class ReturnAuditExtraTests
{
    private static async Task<decimal> OnHand(ReturnPickerTests.Env e)
    {
        e.Ctx.ChangeTracker.Clear();
        var inv = new InventoryService(new StockRepository(e.Ctx), new SettingsRepository(e.Ctx));
        return (await inv.GetPositionAsync(e.Product, e.Warehouse)).QuantityOnHand.ToUnits();
    }

    [Fact]
    public async Task Return_for_a_different_customer_than_the_invoice_is_refused()
    {
        await using var e = await ReturnPickerTests.Env.CreateAsync();
        var sale = await e.PostSale(2m, 50m);                         // invoice of Customer
        var line = (await e.SalesReturns.GetReturnableLinesAsync(sale))[0].LineId;
        await Should.ThrowAsync<DomainException>(() => e.SalesReturns.CreateDraftAsync(new CreateSalesReturnInput(
            new DateOnly(2026, 11, 29), e.Customer2, e.Warehouse, sale, null,
            [new SalesReturnLineInput(line, e.Product, e.ProductUnit, 1m, null)])));
    }

    [Fact]
    public async Task Return_after_the_carton_factor_was_changed_gives_back_exactly_what_was_sold_and_cannot_be_repeated()
    {
        await using var e = await ReturnPickerTests.Env.CreateAsync();
        var carton = await e.Catalog.CreateUnitAsync("كرتونة");
        await e.Catalog.AddProductUnitAsync(e.Product, carton, 12m);
        e.Ctx.ChangeTracker.Clear();
        var cartonPu = (await new CatalogRepository(e.Ctx).GetProductWithUnitsAsync(e.Product))!.Units.Single(u => u.UnitId == carton).Id;
        var before = await OnHand(e);

        var saleId = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(new DateOnly(2026, 11, 29), e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, cartonPu, 1m, 600m)]));
        await e.Sales.PostAsync(saleId, new PostSalesOptions());
        (await OnHand(e)).ShouldBe(before - 12m);

        await e.Catalog.UpdateProductUnitAsync(e.Product, cartonPu, 10m, null);       // owner corrects the factor later
        var line = (await e.SalesReturns.GetReturnableLinesAsync(saleId))[0].LineId;
        var rid = await e.SalesReturns.CreateDraftAsync(new CreateSalesReturnInput(new DateOnly(2026, 11, 29), e.Customer, e.Warehouse, saleId, null,
            [new SalesReturnLineInput(line, e.Product, cartonPu, 1m, null)]));
        await e.SalesReturns.PostAsync(rid, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع"));
        (await OnHand(e)).ShouldBe(before, "a full return of the carton must put back the 12 pieces that left, not 10");
        (await e.SalesReturns.GetReturnableLinesAsync(saleId)).ShouldBeEmpty("the invoice line is fully returned");
    }

    [Fact]
    public async Task Return_receipt_cost_follows_the_source_line_when_one_invoice_has_two_lines_of_one_product_at_different_costs()
    {
        // Same-invoice lines of one product are costed at the same pooled cost today, so different costs are crafted here
        // (what an edit or a per-batch cost would leave behind). The return must use the cost of ITS line.
        await using var e = await ReturnPickerTests.Env.CreateAsync();
        var saleId = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(new DateOnly(2026, 11, 29), e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 2m, 50m), new InvoiceLineInput(e.Product, e.ProductUnit, 3m, 50m)]));
        await e.Sales.PostAsync(saleId, new PostSalesOptions());
        var issues = await e.Ctx.StockMovements.Where(m => m.MovementType == StockMovementType.SaleIssue && m.SourceDocId == saleId)
            .OrderBy(m => m.CreatedAt).ToListAsync();
        issues.Count.ShouldBe(2);
        var lines = await e.SalesReturns.GetReturnableLinesAsync(saleId);
        // craft costs by quantity: the 2-unit movement costs 5.00, the 3-unit movement 9.00
        await e.Ctx.Database.ExecuteSqlRawAsync("UPDATE StockMovements SET UnitCost = 500 WHERE Id = {0}", issues.Single(m => m.BaseQuantity.ToUnits() == -2m).Id);
        await e.Ctx.Database.ExecuteSqlRawAsync("UPDATE StockMovements SET UnitCost = 900 WHERE Id = {0}", issues.Single(m => m.BaseQuantity.ToUnits() == -3m).Id);
        e.Ctx.ChangeTracker.Clear();
        var twoUnitLine = lines.Single(l => l.SoldQuantity.ToUnits() == 2m).LineId;
        var rid = await e.SalesReturns.CreateDraftAsync(new CreateSalesReturnInput(new DateOnly(2026, 11, 29), e.Customer, e.Warehouse, saleId, null,
            [new SalesReturnLineInput(twoUnitLine, e.Product, e.ProductUnit, 2m, null)]));
        await e.SalesReturns.PostAsync(rid, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع"));
        e.Ctx.ChangeTracker.Clear();
        var receipt = await e.Ctx.StockMovements.SingleAsync(m => m.MovementType == StockMovementType.SaleReturnReceipt);
        receipt.UnitCost!.Value.Piastres.ShouldBe(500, "the 2-unit line left at 5.00, so it must come back at 5.00");
    }

    [Fact]
    public async Task Purchase_return_for_a_different_supplier_than_the_invoice_is_refused()
    {
        await using var e = await ReturnPickerTests.Env.CreateAsync();
        var purchase = await e.PostPurchase(2m, 50m);                   // invoice of Supplier
        var line = (await e.PurchaseReturns.GetReturnableLinesAsync(purchase))[0].LineId;
        var supplier2 = await e.Catalog.CreatePartyAsync("S2", "مورد ثاني", PartyType.Supplier);
        await Should.ThrowAsync<DomainException>(() => e.PurchaseReturns.CreateDraftAsync(new CreatePurchaseReturnInput(
            new DateOnly(2026, 11, 29), supplier2, e.Warehouse, purchase, null,
            [new SalesReturnLineInput(line, e.Product, e.ProductUnit, 1m, null)])));
    }

    [Fact]
    public async Task Purchase_return_after_the_carton_factor_was_changed_takes_back_exactly_what_was_bought()
    {
        await using var e = await ReturnPickerTests.Env.CreateAsync();
        var carton = await e.Catalog.CreateUnitAsync("كرتونة");
        await e.Catalog.AddProductUnitAsync(e.Product, carton, 12m);
        e.Ctx.ChangeTracker.Clear();
        var cartonPu = (await new CatalogRepository(e.Ctx).GetProductWithUnitsAsync(e.Product))!.Units.Single(u => u.UnitId == carton).Id;
        var before = await OnHand(e);

        var purchaseId = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(new DateOnly(2026, 11, 29), e.Supplier, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, cartonPu, 1m, 600m)]));
        await e.Purchase.PostAsync(purchaseId);
        (await OnHand(e)).ShouldBe(before + 12m);

        await e.Catalog.UpdateProductUnitAsync(e.Product, cartonPu, 10m, null);       // owner corrects the factor later
        var line = (await e.PurchaseReturns.GetReturnableLinesAsync(purchaseId))[0].LineId;
        var rid = await e.PurchaseReturns.CreateDraftAsync(new CreatePurchaseReturnInput(new DateOnly(2026, 11, 29), e.Supplier, e.Warehouse, purchaseId, null,
            [new SalesReturnLineInput(line, e.Product, cartonPu, 1m, null)]));
        await e.PurchaseReturns.PostAsync(rid, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع"));
        (await OnHand(e)).ShouldBe(before, "a full return of the carton must take back the 12 pieces that came in, not 10");
        (await e.PurchaseReturns.GetReturnableLinesAsync(purchaseId)).ShouldBeEmpty("the invoice line is fully returned");
    }
}
