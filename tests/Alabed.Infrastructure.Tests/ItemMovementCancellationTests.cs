using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Services;
using Alabed.Application.Abstractions;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Returns;
using Alabed.Domain.Entities.Stock;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>PO-71/72 probes: ItemMovementRow.IsCancellation surfaces the stored movement flag as-is.
/// Void reversals are flagged on the cancellation business day; originals and edit deltas are not;
/// legacy rows keep null (unknown), never an inferred false.</summary>
public class ItemMovementCancellationTests
{
    static readonly DateOnly Nov27 = new(2026, 11, 27);
    static readonly DateOnly Dec1 = new(2026, 12, 1);
    static readonly FixedClock VoidClock = new(new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc)); // 12:00 Cairo -> Dec 1

    static ReportsService ReportsFor(SalesPostingTests.Env e) => new(
        new CatalogRepository(e.Ctx), new SalesInvoiceRepository(e.Ctx), new PurchaseInvoiceRepository(e.Ctx),
        new PartyPaymentRepository(e.Ctx), new ExpenseRepository(e.Ctx), new ChequeRepository(e.Ctx),
        new StockRepository(e.Ctx),
        new PartyLedgerService(new CatalogRepository(e.Ctx), new SalesInvoiceRepository(e.Ctx),
            new PurchaseInvoiceRepository(e.Ctx), new PartyPaymentRepository(e.Ctx)),
        purchaseReturns: new PurchaseReturnRepository(e.Ctx));

    static SalesInvoiceService SalesFor(SalesPostingTests.Env e, ISystemClock clock) => new(
        new SalesInvoiceRepository(e.Ctx), new PurchaseInvoiceRepository(e.Ctx),
        new CatalogRepository(e.Ctx), new StockRepository(e.Ctx),
        new DocumentSequenceRepository(e.Ctx), new PartyPaymentRepository(e.Ctx),
        new SettingsRepository(e.Ctx), new UnitOfWork(e.Ctx), clock);

    static PurchaseInvoiceService PurchFor(SalesPostingTests.Env e, ISystemClock clock) => new(
        new PurchaseInvoiceRepository(e.Ctx), new CatalogRepository(e.Ctx), new StockRepository(e.Ctx),
        new DocumentSequenceRepository(e.Ctx), new SettingsRepository(e.Ctx), new UnitOfWork(e.Ctx), clock);

    static PurchaseReturnService PurReturnsFor(SalesPostingTests.Env e, ISystemClock clock) => new(
        new PurchaseReturnRepository(e.Ctx), new PurchaseInvoiceRepository(e.Ctx), new CatalogRepository(e.Ctx),
        new StockRepository(e.Ctx), new DocumentSequenceRepository(e.Ctx), new PartyPaymentRepository(e.Ctx),
        new SettingsRepository(e.Ctx), new UnitOfWork(e.Ctx), clock);

    static async Task<Guid> BuyAsync(SalesPostingTests.Env e, Guid sup, decimal qty, decimal price)
    {
        var id = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(Nov27, sup, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, qty, price)]));
        await e.Purchase.PostAsync(id);
        e.Ctx.ChangeTracker.Clear();
        return id;
    }

    [Fact]
    public async Task Sale_void_flags_the_reversal_on_the_cancellation_day_and_leaves_the_original_unflagged()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        await TestStock.SeedAsync(e.Ctx, e.Product, 10m);
        var sale = await e.Draft(2m, 10m);
        await e.Sales.PostAsync(sale, new PostSalesOptions());
        await SalesFor(e, VoidClock).VoidAsync(sale, "خطأ");
        e.Ctx.ChangeTracker.Clear();
        var rows = await ReportsFor(e).GetItemMovementsAsync(e.Product);
        var issue = rows.Single(r => r.MovementType == StockMovementType.SaleIssue);
        issue.IsCancellation.ShouldBe(false);                                   // original posting is not a cancellation
        var reversal = rows.Single(r => r.MovementType == StockMovementType.SaleReturnReceipt);
        reversal.IsCancellation.ShouldBe(true);
        reversal.BusinessDate.ShouldBe(Dec1);                                   // reversal lives on the void's business day
        issue.BusinessDate.ShouldBe(Nov27);
    }

    [Fact]
    public async Task Edit_repost_delta_is_not_a_cancellation_and_stays_on_the_original_day()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var sup = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        await BuyAsync(e, sup, 10m, 5m);
        var sale = await e.Draft(2m, 20m);
        await e.Sales.PostAsync(sale, new PostSalesOptions());
        var line = (await e.Ctx.SalesInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == sale)).Lines.Single();
        var edit = new SalesInvoiceEditService(new SalesInvoiceRepository(e.Ctx), new PurchaseInvoiceRepository(e.Ctx),
            new CatalogRepository(e.Ctx), new StockRepository(e.Ctx), new PartyPaymentRepository(e.Ctx),
            new SettingsRepository(e.Ctx), new UnitOfWork(e.Ctx),
            new FixedClock(new DateTime(2026, 11, 28, 9, 0, 0, DateTimeKind.Utc)),
            new PostedEditGate(e.Ctx), new AuditLogRepository(e.Ctx),
            new SalesReturnRepository(e.Ctx), new InstallmentRepository(e.Ctx));
        var open = await edit.GetPostedForEditAsync(sale);
        await edit.EditPostedAsync(sale, new EditPostedSalesInput(Nov27, null, e.Customer, null, null, null,
            [new EditPostedLineInput(line.Id, e.Product, e.ProductUnit, 3m, 20m)]), open.Token);
        e.Ctx.ChangeTracker.Clear();
        var rows = await ReportsFor(e).GetItemMovementsAsync(e.Product);
        rows.Count.ShouldBe(3);                                                 // receipt + original issue + edit delta
        rows.ShouldAllBe(r => r.IsCancellation == false);                       // a flipped or dropped flag would fake a cancellation here
        rows.ShouldAllBe(r => r.BusinessDate == Nov27);                         // edit corrects the original day
    }

    [Fact]
    public async Task Purchase_void_flags_exactly_one_cancellation_reversal()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var sup = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        var p = await BuyAsync(e, sup, 10m, 5m);
        await PurchFor(e, VoidClock).VoidAsync(p, "خطأ");
        e.Ctx.ChangeTracker.Clear();
        var rows = await ReportsFor(e).GetItemMovementsAsync(e.Product);
        rows.Single(r => r.MovementType == StockMovementType.PurchaseReceipt).IsCancellation.ShouldBe(false);
        var reversal = rows.Single(r => r.IsCancellation == true);
        reversal.BaseQuantity.Thousandths.ShouldBeLessThan(0);                  // goods go back out
        reversal.BusinessDate.ShouldBe(Dec1);
    }

    [Fact]
    public async Task Sales_return_void_flags_its_reversal_while_posting_rows_stay_unflagged()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        await TestStock.SeedAsync(e.Ctx, e.Product, 10m);
        var sale = await e.Draft(2m, 10m);
        await e.Sales.PostAsync(sale, new PostSalesOptions());
        var svc = SalesReturnTests.Service(e);
        var rid = await svc.CreateDraftAsync(new CreateSalesReturnInput(Nov27, e.Customer, e.Warehouse, null, null,
            [new SalesReturnLineInput(null, e.Product, e.ProductUnit, 1m, 10m)]));
        await svc.PostAsync(rid, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع"));
        await svc.VoidAsync(rid, "خطأ");
        e.Ctx.ChangeTracker.Clear();
        var rows = await ReportsFor(e).GetItemMovementsAsync(e.Product);
        rows.Count(r => r.IsCancellation == true).ShouldBe(1);                  // only the void reversal
        rows.Single(r => r.MovementType == StockMovementType.SaleIssue && r.SourceDocType == DocumentKind.SalesInvoice)
            .IsCancellation.ShouldBe(false);
        rows.Single(r => r.MovementType == StockMovementType.SaleReturnReceipt && r.IsCancellation != true)
            .IsCancellation.ShouldBe(false);                                    // the posted return itself
    }

    [Fact]
    public async Task Purchase_return_void_flags_its_reversal_while_posting_rows_stay_unflagged()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var sup = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        await BuyAsync(e, sup, 10m, 5m);
        var svc = PurReturnsFor(e, new FixedClock(new DateTime(2026, 11, 27, 12, 0, 0, DateTimeKind.Utc)));
        var rid = await svc.CreateDraftAsync(new CreatePurchaseReturnInput(Nov27, sup, e.Warehouse, null, null,
            [new SalesReturnLineInput(null, e.Product, e.ProductUnit, 1m, 5m)]));
        await svc.PostAsync(rid, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع"));
        await PurReturnsFor(e, VoidClock).VoidAsync(rid, "خطأ");
        e.Ctx.ChangeTracker.Clear();
        var rows = await ReportsFor(e).GetItemMovementsAsync(e.Product);
        rows.Count(r => r.IsCancellation == true).ShouldBe(1);
        rows.Count(r => r.IsCancellation == false).ShouldBe(2);                 // purchase receipt + posted return issue
    }

    [Fact]
    public async Task Legacy_movement_with_unknown_flag_reads_back_null_not_false()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var sup = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        await BuyAsync(e, sup, 10m, 5m);
        var movement = await e.Ctx.StockMovements.SingleAsync();
        e.Ctx.Entry(movement).Property(nameof(StockMovement.IsCancellation)).CurrentValue = null;   // pre-17 row shape
        await e.Ctx.SaveChangesAsync();
        e.Ctx.ChangeTracker.Clear();
        var rows = await ReportsFor(e).GetItemMovementsAsync(e.Product);
        rows.Single().IsCancellation.ShouldBeNull();                            // unknown stays unknown
    }
}
