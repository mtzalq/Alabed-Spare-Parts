using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Stock;
using Alabed.Domain.Entities.Returns;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>SUPERVISOR SCRATCH - not for merge. Proof for the v36d review gap: a linked purchase
/// return's stock issue cost comes from LastOrDefault(receipt movements), not from its source line.
/// Two lines of one product at different costs on one purchase invoice: returning the FIRST line
/// must leave stock at ITS cost (1000), not the last line's (2000).</summary>
public class ScratchPurchaseReturnCostTests
{
    [Fact]
    public async Task Linked_purchase_return_takes_its_own_lines_cost_not_the_last_receipts()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var sup = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        var pid = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            new DateOnly(2026, 11, 27), sup, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 2m, 10m),   // line A: 1000 piastres/unit
             new InvoiceLineInput(e.Product, e.ProductUnit, 3m, 20m)])); // line B: 2000 piastres/unit
        await e.Purchase.PostAsync(pid);
        var lines = (await e.Ctx.PurchaseInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == pid)).Lines;
        var lineA = lines.Single(l => l.Quantity.ToUnits() == 2m);

        var svc = new PurchaseReturnService(new PurchaseReturnRepository(e.Ctx), new PurchaseInvoiceRepository(e.Ctx),
            new CatalogRepository(e.Ctx), new StockRepository(e.Ctx), new DocumentSequenceRepository(e.Ctx),
            new PartyPaymentRepository(e.Ctx), new SettingsRepository(e.Ctx), new UnitOfWork(e.Ctx),
            new FixedClock(DateTime.UtcNow));
        var rid = await svc.CreateDraftAsync(new CreatePurchaseReturnInput(new DateOnly(2026, 11, 30), sup, e.Warehouse, pid, null,
            [new SalesReturnLineInput(lineA.Id, e.Product, e.ProductUnit, 2m, null)]));
        await svc.PostAsync(rid, new PostReturnOptions(RefundMethod.CreditBalance, "test"));

        e.Ctx.ChangeTracker.Clear();
        var issue = await e.Ctx.StockMovements.SingleAsync(m => m.MovementType == StockMovementType.PurchaseReturnIssue);
        issue.UnitCost!.Value.Piastres.ShouldBe(1000, "return of line A (2@10) left stock at the LAST receipt's cost (line B, 20)");
    }
}
