using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Returns;
using Alabed.Domain.Entities.Stock;
using Alabed.Domain.Services;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>PO-58 return-at-exhaustion both ways, near-zero legacy/stamped mix, and legacy unkeyed ambiguity.</summary>
public class ScratchClampVoidTests
{
    [Fact]
    public async Task Void_of_clamped_return()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var sup = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        async Task<(Guid, Guid)> Buy(decimal q, decimal c)
        {
            var id = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(new DateOnly(2026, 11, 27), sup, null, e.Warehouse, null, null,
                [new InvoiceLineInput(e.Product, e.ProductUnit, q, c)]));
            await e.Purchase.PostAsync(id);
            e.Ctx.ChangeTracker.Clear();
            return (id, (await e.Ctx.PurchaseInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == id)).Lines.Single().Id);
        }
        var (dear, dearLine) = await Buy(10m, 30m);   // 30000
        await Buy(10m, 10m);                           // pool 20 / 40000
        var sale = await e.Draft(10m, 99m);
        await e.Sales.PostAsync(sale, new PostSalesOptions());   // stamped -20000, pool 10 / 20000
        e.Ctx.ChangeTracker.Clear();
        var svc = new PurchaseReturnService(
            new PurchaseReturnRepository(e.Ctx), new PurchaseInvoiceRepository(e.Ctx), new CatalogRepository(e.Ctx),
            new StockRepository(e.Ctx), new DocumentSequenceRepository(e.Ctx), new PartyPaymentRepository(e.Ctx),
            new SettingsRepository(e.Ctx), new UnitOfWork(e.Ctx), new FixedClock(DateTime.UtcNow));
        var rid = await svc.CreateDraftAsync(new CreatePurchaseReturnInput(new DateOnly(2026, 11, 30), sup, e.Warehouse, dear, null,
            [new SalesReturnLineInput(dearLine, e.Product, e.ProductUnit, 10m, null)]));
        await svc.PostAsync(rid, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع"));
        e.Ctx.ChangeTracker.Clear();
        var issue = await e.Ctx.StockMovements.SingleAsync(m => m.MovementType == StockMovementType.PurchaseReturnIssue);
        issue.CostAmount!.Value.Piastres.ShouldBe(-20000);
        var pos = StockLedger.Replay(await new StockRepository(e.Ctx).GetMovementsAsync(e.Product, e.Warehouse));
        pos.QuantityOnHand.Thousandths.ShouldBe(0);
        pos.RawValue.ShouldBe(0);
        var ret = await e.Ctx.PurchaseReturns.SingleAsync();
        ret.Total.Piastres.ShouldBe(30000);
        ret.ValuationVariance.Piastres.ShouldBe(10000);
        await svc.VoidAsync(rid, "اختبار");
        e.Ctx.ChangeTracker.Clear();
        var pos2 = StockLedger.Replay(await new StockRepository(e.Ctx).GetMovementsAsync(e.Product, e.Warehouse));
        System.Console.WriteLine($"SCRATCH-VOID qty={pos2.QuantityOnHand.Thousandths} raw={pos2.RawValue} stock={pos2.StockValue}");
        var r2 = await e.Ctx.PurchaseReturns.SingleAsync();
        System.Console.WriteLine($"SCRATCH-VOID status={r2.Status} variance={r2.ValuationVariance.Piastres}");
        pos2.RawValue.ShouldBe(20000);
        pos2.QuantityOnHand.Thousandths.ShouldBe(10000);
        r2.Status.ShouldBe(DocumentStatus.Voided);
        r2.ValuationVariance.Piastres.ShouldBe(10000);   // PO-61: audit history stays on the voided document
    }
}
