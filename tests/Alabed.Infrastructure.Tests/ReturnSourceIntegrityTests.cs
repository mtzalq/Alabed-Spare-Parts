using Alabed.Domain.Entities.Returns;
using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;
namespace Alabed.Infrastructure.Tests;
public class ReturnSourceIntegrityTests
{
    private static PurchaseReturnService Purchases(SalesPostingTests.Env e) => new(
        new PurchaseReturnRepository(e.Ctx),new PurchaseInvoiceRepository(e.Ctx),new CatalogRepository(e.Ctx),
        new StockRepository(e.Ctx),new DocumentSequenceRepository(e.Ctx),new PartyPaymentRepository(e.Ctx),
        new SettingsRepository(e.Ctx),new UnitOfWork(e.Ctx),new FixedClock(DateTime.UtcNow));

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Wrong_party_refuses_at_draft_and_again_at_post_without_number_or_stock_change(bool purchase)
    {
        await using var e=await SalesPostingTests.Env.CreateAsync(true);await TestStock.SeedAsync(e.Ctx,e.Product);
        var sup=await e.Catalog.CreatePartyAsync("S1","مورد",PartyType.Supplier);
        Guid source,line;
        if(purchase) { source=await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(new DateOnly(2026,11,27),sup,null,e.Warehouse,null,null,
            [new InvoiceLineInput(e.Product,e.ProductUnit,2m,10m)]));await e.Purchase.PostAsync(source);
            line=(await e.Ctx.PurchaseInvoices.Include(i=>i.Lines).SingleAsync()).Lines.Single().Id; }
        else {source=await e.Draft(2m,20m);await e.Sales.PostAsync(source,new PostSalesOptions());
            line=(await e.Ctx.SalesInvoices.Include(i=>i.Lines).SingleAsync()).Lines.Single().Id;}
        var other=await e.Catalog.CreatePartyAsync("O","آخر",purchase?PartyType.Supplier:PartyType.Customer);
        var sales=SalesReturnTests.Service(e);var buys=Purchases(e);
        Task<Guid> Draft(Guid party)=>purchase?buys.CreateDraftAsync(new CreatePurchaseReturnInput(new DateOnly(2026,11,30),party,e.Warehouse,source,null,
            [new SalesReturnLineInput(line,e.Product,e.ProductUnit,1m,null)])):
            sales.CreateDraftAsync(new CreateSalesReturnInput(new DateOnly(2026,11,30),party,e.Warehouse,source,null,
            [new SalesReturnLineInput(line,e.Product,e.ProductUnit,1m,null)]));
        await Should.ThrowAsync<DomainException>(()=>Draft(other));
        var good=await Draft(purchase?sup:e.Customer);
        // Simulate an old invalid draft persisted before the repair.
        if(purchase) await e.Ctx.Database.ExecuteSqlInterpolatedAsync($"UPDATE PurchaseReturns SET SupplierId={other}");
        else await e.Ctx.Database.ExecuteSqlInterpolatedAsync($"UPDATE SalesReturns SET CustomerId={other}");
        e.Ctx.ChangeTracker.Clear();var before=await e.Ctx.StockMovements.CountAsync();
        await Should.ThrowAsync<DomainException>(()=>purchase?buys.PostAsync(good,new PostReturnOptions(RefundMethod.CreditBalance,"test")):
            sales.PostAsync(good,new PostReturnOptions(RefundMethod.CreditBalance,"test")));
        await e.Ctx.SaveChangesAsync();e.Ctx.ChangeTracker.Clear();
        (await e.Ctx.StockMovements.CountAsync()).ShouldBe(before);
        if(purchase) {(await e.Ctx.PurchaseReturns.SingleAsync()).Status.ShouldBe(DocumentStatus.Draft);(await e.Ctx.PurchaseReturns.SingleAsync()).Number.ShouldBeNull();}
        else {(await e.Ctx.SalesReturns.SingleAsync()).Status.ShouldBe(DocumentStatus.Draft);(await e.Ctx.SalesReturns.SingleAsync()).Number.ShouldBeNull();}
        (await e.Ctx.PartyPayments.CountAsync()).ShouldBe(0);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Source_factor_controls_fractional_return_and_aggregate_cap_even_after_catalog_change(bool purchase)
    {
        await using var e=await SalesPostingTests.Env.CreateAsync(true);await TestStock.SeedAsync(e.Ctx,e.Product);
        var sup=await e.Catalog.CreatePartyAsync("S1","مورد",PartyType.Supplier);
        var box=await e.Catalog.CreateUnitAsync("علبة");await e.Catalog.AddProductUnitAsync(e.Product,box,10m);
        var pu=(await e.Ctx.ProductUnits.SingleAsync(u=>u.ProductId==e.Product&&u.UnitId==box)).Id;
        Guid source,line;
        if(purchase) {source=await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(new DateOnly(2026,11,27),sup,null,e.Warehouse,null,null,
            [new InvoiceLineInput(e.Product,pu,2m,100m)]));await e.Purchase.PostAsync(source);
            line=(await e.Ctx.PurchaseInvoices.Include(i=>i.Lines).SingleAsync()).Lines.Single().Id;}
        else {source=await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(new DateOnly(2026,11,27),e.Customer,null,e.Warehouse,null,null,
            [new InvoiceLineInput(e.Product,pu,2m,100m)]));await e.Sales.PostAsync(source,new PostSalesOptions());
            line=(await e.Ctx.SalesInvoices.Include(i=>i.Lines).SingleAsync()).Lines.Single().Id;}
        await e.Catalog.UpdateProductUnitAsync(e.Product,pu,12m,null);
        var sales=SalesReturnTests.Service(e);var buys=Purchases(e);
        Task<Guid> Draft(decimal qty,int count=1)=>purchase?buys.CreateDraftAsync(new CreatePurchaseReturnInput(new DateOnly(2026,11,30),sup,e.Warehouse,source,null,
            Enumerable.Range(0,count).Select(_=>new SalesReturnLineInput(line,e.Product,pu,qty,null)).ToList())):
            sales.CreateDraftAsync(new CreateSalesReturnInput(new DateOnly(2026,11,30),e.Customer,e.Warehouse,source,null,
            Enumerable.Range(0,count).Select(_=>new SalesReturnLineInput(line,e.Product,pu,qty,null)).ToList()));
        Task Post(Guid id)=>purchase?buys.PostAsync(id,new PostReturnOptions(RefundMethod.CreditBalance,"test")):
            sales.PostAsync(id,new PostReturnOptions(RefundMethod.CreditBalance,"test"));
        // Pre-fix invalid persisted draft must refuse before numbering, without saving anything.
        var bad=await Draft(0.5m);
        if(purchase) await e.Ctx.Database.ExecuteSqlInterpolatedAsync($"UPDATE PurchaseReturnLines SET BaseQuantity=6000 WHERE ReturnId={bad}");
        else await e.Ctx.Database.ExecuteSqlInterpolatedAsync($"UPDATE SalesReturnLines SET BaseQuantity=6000 WHERE ReturnId={bad}");
        e.Ctx.ChangeTracker.Clear();
        await Should.ThrowAsync<DomainException>(()=>Post(bad));await e.Ctx.SaveChangesAsync();
        var first=await Draft(0.5m);await Post(first); // 5base, not6
        var movement=await e.Ctx.StockMovements.SingleAsync(m=>m.SourceDocId==first);
        Math.Abs(movement.BaseQuantity.ToUnits()).ShouldBe(5m);
        if(purchase) (await e.Ctx.PurchaseReturns.Include(r=>r.Lines).SingleAsync(r=>r.Id==first)).Lines.Single().UnitConversionFactor!.Value.ToUnits().ShouldBe(10m);
        else (await e.Ctx.SalesReturns.Include(r=>r.Lines).SingleAsync(r=>r.Id==first)).Lines.Single().UnitConversionFactor!.Value.ToUnits().ShouldBe(10m);
        var invalid=await Draft(0.8m,2);var before=await e.Ctx.StockMovements.CountAsync();
        await Should.ThrowAsync<DomainException>(()=>Post(invalid));await e.Ctx.SaveChangesAsync();
        (await e.Ctx.StockMovements.CountAsync()).ShouldBe(before);
        // A legacy source row without factor still derives from immutable source qty/base,
        // never the catalog. Full remaining1.5 units must mean15base.
        if(purchase) await e.Ctx.Database.ExecuteSqlInterpolatedAsync($"UPDATE PurchaseInvoiceLines SET UnitConversionFactor=NULL WHERE Id={line}");
        else await e.Ctx.Database.ExecuteSqlInterpolatedAsync($"UPDATE SalesInvoiceLines SET UnitConversionFactor=NULL WHERE Id={line}");
        e.Ctx.ChangeTracker.Clear();
        var remaining=await Draft(1.5m);await Post(remaining); // exact remaining15
        var total=await e.Ctx.StockMovements.Where(m=>m.SourceDocId==first||m.SourceDocId==remaining).ToListAsync();
        Math.Abs(total.Sum(m=>m.BaseQuantity.Thousandths)).ShouldBe(20000);
        // Failed post consumed no number: first1, final2.
        if(purchase) (await e.Ctx.PurchaseReturns.SingleAsync(r=>r.Id==remaining)).Number.ShouldBe("2");
        else (await e.Ctx.SalesReturns.SingleAsync(r=>r.Id==remaining)).Number.ShouldBe("2");
    }
    [Fact]
    public async Task Same_quantity_different_cost_sales_lines_are_attributed_per_line_on_v37()
    {
        // v37 (schema15): issues carry SourceLineId, so attribution is provable per line, not ambiguous.
        // The legacy NULL-key refusal is pinned by ConservationReturnTests.Legacy_unkeyed_ambiguous_sales_lines_still_refuse.
        await using var e=await SalesPostingTests.Env.CreateAsync(true);
        var sup=await e.Catalog.CreatePartyAsync("S1","مورد",PartyType.Supplier);
        await e.Purchase.PostAsync(await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(new DateOnly(2026,11,26),sup,null,e.Warehouse,null,null,
            [new InvoiceLineInput(e.Product,e.ProductUnit,10m,5m)])));
        var sale=await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(new DateOnly(2026,11,27),e.Customer,null,e.Warehouse,null,null,
            [new InvoiceLineInput(e.Product,e.ProductUnit,2m,20m),new InvoiceLineInput(e.Product,e.ProductUnit,2m,30m)]));
        await e.Sales.PostAsync(sale,new PostSalesOptions());
        e.Ctx.ChangeTracker.Clear();
        var invoice=await e.Ctx.SalesInvoices.Include(i=>i.Lines).SingleAsync();
        var first=invoice.Lines.OrderBy(l=>l.LineNo).First().Id;
        var second=invoice.Lines.OrderBy(l=>l.LineNo).Last().Id;
        // Purchases at one cost give both lines the same cost, which would hide a broken keyed attribution.
        // Give the two keyed issues different values (keys kept) so only per-line allocation returns the right one.
        var issue1=await e.Ctx.StockMovements.SingleAsync(m=>m.SourceDocId==sale && m.SourceLineId==first);
        var issue2=await e.Ctx.StockMovements.SingleAsync(m=>m.SourceDocId==sale && m.SourceLineId==second);
        await e.Ctx.Database.ExecuteSqlInterpolatedAsync($"UPDATE StockMovements SET UnitCost=500, CostAmount=-1000 WHERE Id={issue1.Id}");
        await e.Ctx.Database.ExecuteSqlInterpolatedAsync($"UPDATE StockMovements SET UnitCost=900, CostAmount=-1800 WHERE Id={issue2.Id}");
        e.Ctx.ChangeTracker.Clear();
        var svc=SalesReturnTests.Service(e);
        var rid=await svc.CreateDraftAsync(new CreateSalesReturnInput(new DateOnly(2026,11,30),e.Customer,e.Warehouse,sale,null,
            [new SalesReturnLineInput(second,e.Product,e.ProductUnit,1m,null),new SalesReturnLineInput(first,e.Product,e.ProductUnit,1m,null)]));
        await svc.PostAsync(rid,new PostReturnOptions(RefundMethod.CreditBalance,"test"));
        e.Ctx.ChangeTracker.Clear();
        var receipts=await e.Ctx.StockMovements.Where(m=>m.MovementType==StockMovementType.SaleReturnReceipt && m.SourceDocId==rid).ToListAsync();
        receipts.Count.ShouldBe(2);
        receipts.Single(m=>m.CostLayerId==issue2.Id).CostAmount!.Value.Piastres.ShouldBe(900);
        receipts.Single(m=>m.CostLayerId==issue1.Id).CostAmount!.Value.Piastres.ShouldBe(500);
        receipts.Single(m=>m.CostLayerId==issue2.Id).UnitCost!.Value.Piastres.ShouldBe(900);
    }

}
