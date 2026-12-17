using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Returns;
using Alabed.Domain.Entities.Stock;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>Owner rule 2026-11-30: no negative balance anywhere; old negatives are zeroed only by the button action.</summary>
public class NoNegativeStockTests
{
    private static async Task<(SalesPostingTests.Env E, Guid Supplier)> StartAsync()
    {
        var e = await SalesPostingTests.Env.CreateAsync(trackInventory: true); // no seed: balance starts at 0
        var supplier = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        return (e, supplier);
    }

    private static async Task BuyAsync(SalesPostingTests.Env e, Guid supplier, decimal qty)
    {
        var p = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            new DateOnly(2026, 11, 27), supplier, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, qty, 10m)]));
        await e.Purchase.PostAsync(p);
    }

    [Fact]
    public async Task Selling_a_product_with_zero_stock_is_refused_in_arabic_and_takes_no_number()
    {
        var (e, _) = await StartAsync();
        await using var _e = e;
        var id = await e.Draft(1m, 10m);
        var ex = await Should.ThrowAsync<DomainException>(() => e.Sales.PostAsync(id, new PostSalesOptions()));
        ex.Message.ShouldBe("«بلية 30205» رصيده صفر، مينفعش يتباع.");
        (await e.Ctx.StockMovements.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task Two_lines_of_one_product_cannot_together_exceed_the_balance()
    {
        var (e, supplier) = await StartAsync();
        await using var _e = e;
        await BuyAsync(e, supplier, 10m);
        var id = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            new DateOnly(2026, 11, 27), e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 6m, 10m),
             new InvoiceLineInput(e.Product, e.ProductUnit, 6m, 10m)]));
        var ex = await Should.ThrowAsync<DomainException>(() => e.Sales.PostAsync(id, new PostSalesOptions()));
        ex.Message.ShouldBe("الرصيد المتاح من «بلية 30205» هو 4 بس، مينفعش تبيع أكتر من كده.");
    }

    [Fact]
    public async Task Voiding_a_purchase_whose_goods_were_sold_is_refused_and_changes_nothing()
    {
        var (e, supplier) = await StartAsync();
        await using var _e = e;
        await BuyAsync(e, supplier, 5m);
        var purchaseId = (await e.Ctx.PurchaseInvoices.SingleAsync()).Id;
        var sale = await e.Draft(3m, 20m);
        await e.Sales.PostAsync(sale, new PostSalesOptions());

        var ex = await Should.ThrowAsync<DomainException>(() => e.Purchase.VoidAsync(purchaseId, "غلط"));
        ex.Message.ShouldContain("مينفعش");
        e.Ctx.ChangeTracker.Clear();
        (await e.Ctx.PurchaseInvoices.SingleAsync()).Status.ShouldBe(DocumentStatus.Posted);
        (await e.Ctx.StockMovements.CountAsync(m => m.MovementType == StockMovementType.PurchaseReversal)).ShouldBe(0);
    }

    [Fact]
    public async Task Allow_negative_stock_cannot_be_turned_on_and_tracking_is_always_on()
    {
        var (e, _) = await StartAsync();
        await using var _e = e;
        await Should.ThrowAsync<DomainException>(() => e.Settings.SetAllowNegativeStockAsync(true));
        await e.Settings.SetAllowNegativeStockAsync(false); // harmless
        (await e.Settings.AllowNegativeStockAsync()).ShouldBeFalse();
        await e.Settings.SetTrackInventoryAsync(false);
        (await e.Settings.TrackInventoryAsync()).ShouldBeTrue();
    }

    [Fact]
    public async Task Old_negative_balances_are_listed_then_zeroed_by_the_action_with_one_audit_row()
    {
        var (e, _) = await StartAsync();
        await using var _e = e;
        // Simulate pre-rule data: a sale issue of 3 with nothing in stock (balance -3).
        var t = new DateTime(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc);
        e.Ctx.StockMovements.Add(new StockMovement(e.Product, e.Warehouse, null, Quantity.FromUnits(-3m), null,
            StockMovementType.SaleIssue, DocumentKind.SalesInvoice, Guid.NewGuid(), t, t));
        await e.Ctx.SaveChangesAsync();

        var svc = new NegativeStockService(new StockRepository(e.Ctx), new CatalogRepository(e.Ctx),
            new UnitOfWork(e.Ctx), new FixedClock(new DateTime(2026, 11, 30, 10, 0, 0, DateTimeKind.Utc)),
            new AuditLogRepository(e.Ctx));

        var rows = await svc.GetNegativeBalancesAsync();
        rows.Count.ShouldBe(1);
        rows[0].OnHand.ShouldBe(-3m);
        rows[0].ProductName.ShouldBe("بلية 30205");
        (await e.Ctx.StockMovements.CountAsync()).ShouldBe(1); // listing writes nothing

        // still cannot sell while negative
        var id = await e.Draft(1m, 10m);
        await Should.ThrowAsync<DomainException>(() => e.Sales.PostAsync(id, new PostSalesOptions()));

        var fixedRows = await svc.ZeroNegativeBalancesAsync();
        fixedRows.Count.ShouldBe(1);
        var inv = new InventoryService(new StockRepository(e.Ctx), new SettingsRepository(e.Ctx));
        (await inv.GetPositionAsync(e.Product, e.Warehouse)).QuantityOnHand.Thousandths.ShouldBe(0);
        (await e.Ctx.StockMovements.CountAsync()).ShouldBe(2); // nothing deleted, one correction added
        (await e.Ctx.AuditLogs.CountAsync(a => a.Action == "Stock.ZeroNegativeBalances")).ShouldBe(1);
        (await svc.GetNegativeBalancesAsync()).ShouldBeEmpty();
        (await svc.ZeroNegativeBalancesAsync()).ShouldBeEmpty(); // idempotent
    }

    [Fact]
    public async Task Purchase_return_of_goods_already_sold_is_refused_and_takes_no_number()
    {
        var (e, supplier) = await StartAsync();
        await using var _e = e;
        await BuyAsync(e, supplier, 10m);
        var purchase = await e.Ctx.PurchaseInvoices.Include(i => i.Lines).SingleAsync();
        await e.Sales.PostAsync(await e.Draft(8m, 20m), new PostSalesOptions()); // balance 2

        var svc = new PurchaseReturnService(new PurchaseReturnRepository(e.Ctx), new PurchaseInvoiceRepository(e.Ctx),
            new CatalogRepository(e.Ctx), new StockRepository(e.Ctx), new DocumentSequenceRepository(e.Ctx),
            new PartyPaymentRepository(e.Ctx), new SettingsRepository(e.Ctx), new UnitOfWork(e.Ctx),
            new FixedClock(new DateTime(2026, 11, 27, 12, 0, 0, DateTimeKind.Utc)));
        var id = await svc.CreateDraftAsync(new CreatePurchaseReturnInput(
            new DateOnly(2026, 11, 27), supplier, null, purchase.Id, null,
            [new SalesReturnLineInput(purchase.Lines.Single().Id, e.Product, e.ProductUnit, 5m, null)]));
        var ex = await Should.ThrowAsync<DomainException>(() =>
            svc.PostAsync(id, new PostReturnOptions(RefundMethod.CreditBalance, "عيب")));
        ex.Message.ShouldBe("مينفعش: رصيد «بلية 30205» 2 بس.");
        e.Ctx.ChangeTracker.Clear();
        (await e.Ctx.StockMovements.CountAsync(m => m.MovementType == StockMovementType.PurchaseReturnIssue)).ShouldBe(0);
        (await e.Ctx.PurchaseReturns.SingleAsync()).Status.ShouldBe(DocumentStatus.Draft);

        // a return within the balance still posts
        var ok = await svc.CreateDraftAsync(new CreatePurchaseReturnInput(
            new DateOnly(2026, 11, 27), supplier, null, purchase.Id, null,
            [new SalesReturnLineInput(purchase.Lines.Single().Id, e.Product, e.ProductUnit, 2m, null)]));
        (await svc.PostAsync(ok, new PostReturnOptions(RefundMethod.CreditBalance, "عيب"))).ShouldBe("1");
    }

    [Fact]
    public async Task Voiding_a_sales_return_whose_goods_were_sold_again_is_refused_and_changes_nothing()
    {
        var e = await SalesPostingTests.Env.CreateAsync(trackInventory: true);
        await using var _e = e;
        var supplier = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        await BuyAsync(e, supplier, 10m);
        var saleId = await e.Draft(6m, 20m);
        await e.Sales.PostAsync(saleId, new PostSalesOptions()); // balance 4
        var line = (await e.Ctx.SalesInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == saleId)).Lines.Single();

        var svc = SalesReturnTests.Service(e);
        var rid = await svc.CreateDraftAsync(new CreateSalesReturnInput(
            new DateOnly(2026, 11, 27), e.Customer, null, saleId, null,
            [new SalesReturnLineInput(line.Id, e.Product, e.ProductUnit, 3m, null)]));
        await svc.PostAsync(rid, new PostReturnOptions(RefundMethod.CreditBalance, "عيب")); // balance 7
        await e.Sales.PostAsync(await e.Draft(6m, 20m), new PostSalesOptions()); // balance 1

        var ex = await Should.ThrowAsync<DomainException>(() => svc.VoidAsync(rid, "غلط"));
        ex.Message.ShouldBe("مينفعش: رصيد «بلية 30205» 1 بس.");
        e.Ctx.ChangeTracker.Clear();
        (await e.Ctx.SalesReturns.SingleAsync()).Status.ShouldBe(DocumentStatus.Posted);
    }
}
