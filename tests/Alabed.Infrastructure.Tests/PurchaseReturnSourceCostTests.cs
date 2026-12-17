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
/// <summary>v36d: a linked purchase return issues at ITS source line's recorded receipt cost.</summary>
public class PurchaseReturnSourceCostTests
{
    private static PurchaseReturnService Service(SalesPostingTests.Env e)=>new(
        new PurchaseReturnRepository(e.Ctx),new PurchaseInvoiceRepository(e.Ctx),new CatalogRepository(e.Ctx),
        new StockRepository(e.Ctx),new DocumentSequenceRepository(e.Ctx),new PartyPaymentRepository(e.Ctx),
        new SettingsRepository(e.Ctx),new UnitOfWork(e.Ctx),new FixedClock(DateTime.UtcNow));

    private static async Task<(Guid Invoice,Guid LineA,Guid LineB)> TwoLinesAsync(
        SalesPostingTests.Env e,Guid sup,InvoiceLineInput a,InvoiceLineInput b,decimal charges=0m,DiscountKind kind=DiscountKind.None,decimal disc=0m)
    {
        var id=await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(new DateOnly(2026,11,27),sup,null,e.Warehouse,null,null,
            [a,b],OtherCharges:charges,InvoiceDiscountKind:kind,InvoiceDiscountValue:disc));
        await e.Purchase.PostAsync(id);e.Ctx.ChangeTracker.Clear();
        var lines=(await e.Ctx.PurchaseInvoices.Include(i=>i.Lines).SingleAsync(i=>i.Id==id)).Lines;
        var ordered=lines.OrderBy(l=>l.LineNo).ToList();
        return (id,ordered[0].Id,ordered[1].Id);
    }

    [Fact]
    public async Task Return_of_the_first_line_issues_at_its_own_recorded_receipt_cost()
    {
        await using var e=await SalesPostingTests.Env.CreateAsync(true);
        var sup=await e.Catalog.CreatePartyAsync("S1","مورد",PartyType.Supplier);
        var (inv,lineA,_)=await TwoLinesAsync(e,sup,new InvoiceLineInput(e.Product,e.ProductUnit,2m,10m),
            new InvoiceLineInput(e.Product,e.ProductUnit,3m,20m));
        var svc=Service(e);
        var rid=await svc.CreateDraftAsync(new CreatePurchaseReturnInput(new DateOnly(2026,11,30),sup,e.Warehouse,inv,null,
            [new SalesReturnLineInput(lineA,e.Product,e.ProductUnit,2m,null)]));
        await svc.PostAsync(rid,new PostReturnOptions(RefundMethod.CreditBalance,"test"));
        e.Ctx.ChangeTracker.Clear();
        var issue=await e.Ctx.StockMovements.SingleAsync(m=>m.MovementType==StockMovementType.PurchaseReturnIssue);
        issue.UnitCost!.Value.Piastres.ShouldBe(1000);
        var receipts=await e.Ctx.StockMovements.Where(m=>m.MovementType==StockMovementType.PurchaseReceipt).ToListAsync();
        receipts.Single(m=>m.BaseQuantity.ToUnits()==3m).UnitCost!.Value.Piastres.ShouldBe(2000); // untouched
    }

    [Fact] public async Task Purchase_return_preview_total_equals_the_posted_total_and_persists_nothing()
    {
        await using var e=await SalesPostingTests.Env.CreateAsync();
        var sup=await e.Catalog.CreatePartyAsync("S1","مورد",PartyType.Supplier);
        var (inv,lineA,_)=await TwoLinesAsync(e,sup,new InvoiceLineInput(e.Product,e.ProductUnit,2m,10m),
            new InvoiceLineInput(e.Product,e.ProductUnit,3m,20m),7m,DiscountKind.Percentage,10m);
        var svc=Service(e);
        var input=new CreatePurchaseReturnInput(new DateOnly(2026,11,30),sup,e.Warehouse,inv,null,[new SalesReturnLineInput(lineA,e.Product,e.ProductUnit,1m,null)]);
        var preview=await svc.PreviewTotalAsync(input);
        (await e.Ctx.PurchaseReturns.CountAsync()).ShouldBe(0);
        var rid=await svc.CreateDraftAsync(input);
        e.Ctx.ChangeTracker.Clear();
        (await e.Ctx.PurchaseReturns.SingleAsync(r=>r.Id==rid)).Total.ShouldBe(preview.Total);
        preview.HeaderDiscountShare.Piastres.ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task Receipt_cost_includes_the_header_discount_and_charges_share_and_the_return_issues_at_that_cost()
    {
        await using var e=await SalesPostingTests.Env.CreateAsync(true);
        var sup=await e.Catalog.CreatePartyAsync("S1","مورد",PartyType.Supplier);
        // 2@10 and 3@20, header discount 10% + charges 7.
        // Premise change (owner decision, review item D): IAS 2 - the cost of purchase is net of trade discounts and includes
        // transport, so freight-in is inventory cost and the return must issue at the same cost the goods came in at.
        // Lines 20.00 + 60.00; discount 8.00 and charges 7.00 shared pro rata. Line A: 20.00 - 2.00 + 1.75 = 19.75 over 2 pieces = 9.875, issued at 9.88.
        var (inv,lineA,_)=await TwoLinesAsync(e,sup,new InvoiceLineInput(e.Product,e.ProductUnit,2m,10m),
            new InvoiceLineInput(e.Product,e.ProductUnit,3m,20m),7m,DiscountKind.Percentage,10m);
        var displayed=(await e.Ctx.PurchaseInvoices.Include(i=>i.Lines).SingleAsync(i=>i.Id==inv)).Lines.Single(l=>l.Id==lineA).UnitCost;
        displayed.Piastres.ShouldBe(1000);
        var svc=Service(e);
        var rid=await svc.CreateDraftAsync(new CreatePurchaseReturnInput(new DateOnly(2026,11,30),sup,e.Warehouse,inv,null,
            [new SalesReturnLineInput(lineA,e.Product,e.ProductUnit,1m,null)]));
        await svc.PostAsync(rid,new PostReturnOptions(RefundMethod.CreditBalance,"test"));
        e.Ctx.ChangeTracker.Clear();
        var issue=await e.Ctx.StockMovements.SingleAsync(m=>m.MovementType==StockMovementType.PurchaseReturnIssue);
        issue.UnitCost!.Value.Piastres.ShouldBe(988); // receipt cost incl. discount and charges share
        (await e.Ctx.PurchaseInvoices.SingleAsync()).OtherCharges.Piastres.ShouldBe(700);
    }

    [Fact]
    public async Task Unknown_receipt_cost_returns_without_inventing_a_cost()
    {
        await using var e=await SalesPostingTests.Env.CreateAsync(true);
        var sup=await e.Catalog.CreatePartyAsync("S1","مورد",PartyType.Supplier);
        var (inv,lineA,_)=await TwoLinesAsync(e,sup,new InvoiceLineInput(e.Product,e.ProductUnit,2m,10m),
            new InvoiceLineInput(e.Product,e.ProductUnit,3m,20m));
        var receipt=(await e.Ctx.StockMovements.Where(m=>m.MovementType==StockMovementType.PurchaseReceipt).ToListAsync()).Single(m=>m.BaseQuantity.ToUnits()==2m);
        await e.Ctx.Database.ExecuteSqlInterpolatedAsync($"UPDATE StockMovements SET UnitCost=NULL, CostUnknown=1 WHERE Id={receipt.Id}");
        e.Ctx.ChangeTracker.Clear();
        var svc=Service(e);
        var rid=await svc.CreateDraftAsync(new CreatePurchaseReturnInput(new DateOnly(2026,11,30),sup,e.Warehouse,inv,null,
            [new SalesReturnLineInput(lineA,e.Product,e.ProductUnit,2m,null)]));
        await svc.PostAsync(rid,new PostReturnOptions(RefundMethod.CreditBalance,"test"));
        e.Ctx.ChangeTracker.Clear();
        var issue=await e.Ctx.StockMovements.SingleAsync(m=>m.MovementType==StockMovementType.PurchaseReturnIssue);
        issue.UnitCost.ShouldBeNull();
        issue.CostUnknown.ShouldBeTrue();
    }

    [Fact]
    public async Task Ambiguous_same_quantity_different_cost_purchase_lines_refuse_before_numbering()
    {
        await using var e=await SalesPostingTests.Env.CreateAsync(true);
        var sup=await e.Catalog.CreatePartyAsync("S1","مورد",PartyType.Supplier);
        var (inv,lineA,_)=await TwoLinesAsync(e,sup,new InvoiceLineInput(e.Product,e.ProductUnit,2m,10m),
            new InvoiceLineInput(e.Product,e.ProductUnit,2m,20m));
        var svc=Service(e);
        var rid=await svc.CreateDraftAsync(new CreatePurchaseReturnInput(new DateOnly(2026,11,30),sup,e.Warehouse,inv,null,
            [new SalesReturnLineInput(lineA,e.Product,e.ProductUnit,1m,null)]));
        var before=await e.Ctx.StockMovements.CountAsync();
        var ex=await Should.ThrowAsync<DomainException>(()=>svc.PostAsync(rid,new PostReturnOptions(RefundMethod.CreditBalance,"test")));
        ex.Message.ShouldContain("مش محددة بأمان");
        await e.Ctx.SaveChangesAsync();e.Ctx.ChangeTracker.Clear();
        (await e.Ctx.PurchaseReturns.SingleAsync()).Number.ShouldBeNull();
        (await e.Ctx.PurchaseReturns.SingleAsync()).Status.ShouldBe(DocumentStatus.Draft);
        (await e.Ctx.StockMovements.CountAsync()).ShouldBe(before);
        (await e.Ctx.PartyPayments.CountAsync()).ShouldBe(0);
        // A single shared cost across candidates is provable and must still post.
        await e.Ctx.Database.ExecuteSqlInterpolatedAsync($"UPDATE StockMovements SET UnitCost=1500 WHERE SourceDocId={inv} AND MovementType=1");
        e.Ctx.ChangeTracker.Clear();
        var ok=await svc.CreateDraftAsync(new CreatePurchaseReturnInput(new DateOnly(2026,11,30),sup,e.Warehouse,inv,null,
            [new SalesReturnLineInput(lineA,e.Product,e.ProductUnit,1m,null)]));
        await svc.PostAsync(ok,new PostReturnOptions(RefundMethod.CreditBalance,"test"));
        e.Ctx.ChangeTracker.Clear();
        (await e.Ctx.StockMovements.SingleAsync(m=>m.MovementType==StockMovementType.PurchaseReturnIssue)).UnitCost!.Value.Piastres.ShouldBe(1500);
    }
}
