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

/// <summary>Tester extras for the no-negative-stock spec relayed by Main (2026-11-30): refusals change nothing, stocktake never below zero, correction is idempotent.</summary>
public class NoNegativeStockExtraTests
{
    // The shared Env seeds 100000 units; take the balance down to exactly zero first.
    private static async Task<ReturnPickerTests.Env> ZeroEnvAsync()
    {
        var e = await ReturnPickerTests.Env.CreateAsync();
        var t = new DateTime(2020, 1, 2, 0, 0, 0, DateTimeKind.Utc);
        e.Ctx.StockMovements.Add(new StockMovement(e.Product, e.Warehouse, null, Quantity.FromUnits(-100000m), null,
            StockMovementType.SaleIssue, DocumentKind.SalesInvoice, Guid.NewGuid(), t, t));
        await e.Ctx.SaveChangesAsync();
        return e;
    }

    private static async Task<decimal> OnHand(ReturnPickerTests.Env e, Guid? warehouse = null)
    {
        e.Ctx.ChangeTracker.Clear();
        var inv = new InventoryService(new StockRepository(e.Ctx), new SettingsRepository(e.Ctx));
        return (await inv.GetPositionAsync(e.Product, warehouse ?? e.Warehouse)).QuantityOnHand.ToUnits();
    }

    [Fact]
    public async Task Purchase_return_that_would_go_below_zero_is_refused_and_changes_nothing_but_a_fitting_one_posts()
    {
        await using var e = await ZeroEnvAsync();
        var purchase = await e.PostPurchase(5m, 10m);
        await e.PostSale(3m, 20m);                       // balance 2
        var lineId = (await e.PurchaseReturns.GetReturnableLinesAsync(purchase))[0].LineId;

        var draft = await e.PurchaseReturns.CreateDraftAsync(new CreatePurchaseReturnInput(
            new DateOnly(2026, 11, 29), e.Supplier, e.Warehouse, purchase, null,
            [new SalesReturnLineInput(lineId, e.Product, e.ProductUnit, 4m, null)]));
        var movementsBefore = await e.Ctx.StockMovements.CountAsync();
        var ex = await Should.ThrowAsync<DomainException>(() =>
            e.PurchaseReturns.PostAsync(draft, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع")));
        ex.Message.ShouldContain("مينفعش");
        e.Ctx.ChangeTracker.Clear();
        (await e.Ctx.StockMovements.CountAsync()).ShouldBe(movementsBefore);
        (await e.Ctx.PurchaseReturns.SingleAsync()).Status.ShouldBe(DocumentStatus.Draft);
        (await OnHand(e)).ShouldBe(2m);

        await e.PostPurchaseReturn(purchase, lineId, 2m); // exactly the balance: allowed, ends at 0
        (await OnHand(e)).ShouldBe(0m);
    }

    [Fact]
    public async Task Voiding_a_sales_return_whose_goods_were_sold_again_is_refused_and_keeps_it_posted()
    {
        await using var e = await ZeroEnvAsync();
        await e.PostPurchase(10m, 10m);
        var sale = await e.PostSale(4m, 20m);
        var lineId = (await e.SalesReturns.GetReturnableLinesAsync(sale))[0].LineId;
        var retId = await e.SalesReturns.CreateDraftAsync(new CreateSalesReturnInput(
            new DateOnly(2026, 11, 29), e.Customer, e.Warehouse, sale, null,
            [new SalesReturnLineInput(lineId, e.Product, e.ProductUnit, 4m, null)]));
        await e.SalesReturns.PostAsync(retId, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع")); // balance 10
        await e.PostSale(8m, 20m);                                                                      // balance 2

        var ex = await Should.ThrowAsync<DomainException>(() => e.SalesReturns.VoidAsync(retId, "غلط"));
        ex.Message.ShouldContain("مينفعش");
        e.Ctx.ChangeTracker.Clear();
        (await e.Ctx.SalesReturns.SingleAsync()).Status.ShouldBe(DocumentStatus.Posted);
        (await OnHand(e)).ShouldBe(2m);
    }

    [Fact]
    public async Task Transfer_over_the_balance_is_refused_in_one_or_two_lines_and_takes_no_number_or_movement()
    {
        await using var e = await ZeroEnvAsync();
        await e.PostPurchase(5m, 10m);
        var second = await e.Catalog.CreateWarehouseAsync("الفرع");
        var c = e.Ctx;
        var svc = new WarehouseTransferService(new StockTransferRepository(c), new StockRepository(c), new CatalogRepository(c),
            new SettingsRepository(c), new DocumentSequenceRepository(c), new UnitOfWork(c),
            new FixedClock(new DateTime(2026, 11, 30, 10, 0, 0, DateTimeKind.Utc)));
        var before = await c.StockMovements.CountAsync();

        await Should.ThrowAsync<DomainException>(() => svc.TransferAsync(new DateOnly(2026, 11, 30), e.Warehouse, second,
            [new StockTransferLineInput(e.Product, 6m)]));
        await Should.ThrowAsync<DomainException>(() => svc.TransferAsync(new DateOnly(2026, 11, 30), e.Warehouse, second,
            [new StockTransferLineInput(e.Product, 3m), new StockTransferLineInput(e.Product, 3m)]));
        c.ChangeTracker.Clear();
        (await c.StockMovements.CountAsync()).ShouldBe(before);
        (await c.StockTransfers.CountAsync()).ShouldBe(0);

        await svc.TransferAsync(new DateOnly(2026, 11, 30), e.Warehouse, second, [new StockTransferLineInput(e.Product, 5m)]);
        (await OnHand(e)).ShouldBe(0m);
        (await OnHand(e, second)).ShouldBe(5m);
    }

    [Fact]
    public async Task Sale_of_exactly_the_balance_across_two_lines_posts_and_one_more_unit_is_refused()
    {
        await using var e = await ZeroEnvAsync();
        await e.PostPurchase(6m, 10m);
        Task<Guid> Draft(decimal a, decimal b) => e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            new DateOnly(2026, 11, 29), e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, a, 10m), new InvoiceLineInput(e.Product, e.ProductUnit, b, 10m)]));
        var tooMuch = await Draft(3m, 3.001m);
        await Should.ThrowAsync<DomainException>(() => e.Sales.PostAsync(tooMuch, new PostSalesOptions()));
        (await OnHand(e)).ShouldBe(6m);
        var exact = await Draft(3m, 3m);
        await e.Sales.PostAsync(exact, new PostSalesOptions());
        (await OnHand(e)).ShouldBe(0m);
    }

    [Fact]
    public async Task Stocktake_rejects_negative_counts_and_a_zero_count_sets_the_book_to_zero_not_below()
    {
        await using var e = await ZeroEnvAsync();
        await e.PostPurchase(5m, 10m);
        var c = e.Ctx;
        var svc = new StockCountService(new StockCountRepository(c), new StockRepository(c),
            new DocumentSequenceRepository(c), new UnitOfWork(c), new FixedClock(new DateTime(2026, 11, 30, 10, 0, 0, DateTimeKind.Utc)));
        var s = await svc.CreateSessionAsync(new DateOnly(2026, 11, 30), e.Warehouse);
        await Should.ThrowAsync<DomainException>(() => svc.SetCountAsync(s, e.Product, -1m));
        await svc.SetCountAsync(s, e.Product, 0m);
        await svc.ApproveAsync(s);
        (await OnHand(e)).ShouldBe(0m);

        // a count above the book raises it (counted number wins), never a negative result
        var s2 = await svc.CreateSessionAsync(new DateOnly(2026, 11, 30), e.Warehouse);
        await svc.SetCountAsync(s2, e.Product, 7m);
        await svc.ApproveAsync(s2);
        (await OnHand(e)).ShouldBe(7m);
    }

    [Fact]
    public async Task Correction_button_only_touches_negative_rows_and_a_second_press_adds_nothing()
    {
        await using var e = await ZeroEnvAsync();
        await e.PostPurchase(5m, 10m);   // healthy row: +5
        var t = new DateTime(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc);
        var second = await e.Catalog.CreateWarehouseAsync("الفرع");
        e.Ctx.StockMovements.Add(new StockMovement(e.Product, second, null, Quantity.FromUnits(-2m), null,
            StockMovementType.SaleIssue, DocumentKind.SalesInvoice, Guid.NewGuid(), t, t));
        await e.Ctx.SaveChangesAsync();
        var c = e.Ctx;
        var svc = new NegativeStockService(new StockRepository(c), new CatalogRepository(c), new UnitOfWork(c),
            new FixedClock(new DateTime(2026, 11, 30, 10, 0, 0, DateTimeKind.Utc)), new AuditLogRepository(c));

        var rows = await svc.GetNegativeBalancesAsync();
        rows.Count.ShouldBe(1);
        rows[0].WarehouseId.ShouldBe(second);
        var before = await c.StockMovements.CountAsync();

        (await svc.ZeroNegativeBalancesAsync()).Count.ShouldBe(1);
        (await c.StockMovements.CountAsync()).ShouldBe(before + 1);
        (await svc.ZeroNegativeBalancesAsync()).ShouldBeEmpty();
        (await c.StockMovements.CountAsync()).ShouldBe(before + 1);
        (await c.AuditLogs.CountAsync(a => a.Action == "Stock.ZeroNegativeBalances")).ShouldBe(1);
        (await OnHand(e)).ShouldBe(5m);          // healthy warehouse untouched
        (await OnHand(e, second)).ShouldBe(0m);
    }
}
