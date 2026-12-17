using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Returns;
using Alabed.Domain.Services;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

public class CrossWarehouseReturnExtraTests
{
    static PurchaseReturnService Gateway(SalesPostingTests.Env e) => new(new PurchaseReturnRepository(e.Ctx),new PurchaseInvoiceRepository(e.Ctx),new CatalogRepository(e.Ctx),new StockRepository(e.Ctx),new DocumentSequenceRepository(e.Ctx),new PartyPaymentRepository(e.Ctx),new SettingsRepository(e.Ctx),new UnitOfWork(e.Ctx),new FixedClock(new(2026,11,27,12,0,0,DateTimeKind.Utc)));
    static async Task<Guid> Buy(SalesPostingTests.Env e,Guid supplier,Guid wh,decimal quantity,decimal price)
    {
        var id=await e.Purchase.CreateDraftAsync(new(new(2026,11,27),supplier,null,wh,null,null,[new InvoiceLineInput(e.Product,e.ProductUnit,quantity,price)]));
        await e.Purchase.PostAsync(id); return id;
    }
    [Fact]
    public async Task Purchase_return_chosen_pool_guard_refuses_even_when_source_pool_has_stock_without_pending_writes()
    {
        await using var e=await SalesPostingTests.Env.CreateAsync(true);
        var supplier=await e.Catalog.CreatePartyAsync("S","مورد",PartyType.Supplier); var other=await e.Catalog.CreateWarehouseAsync("آخر");
        var source=await Buy(e,supplier,e.Warehouse,10,20);
        var line=(await e.Ctx.PurchaseInvoices.Include(x=>x.Lines).SingleAsync(x=>x.Id==source)).Lines.Single().Id;
        var svc=Gateway(e); var id=await svc.CreateDraftAsync(new(new(2026,11,27),supplier,other,source,null,[new SalesReturnLineInput(line,e.Product,e.ProductUnit,1,null)]));
        var before=await e.Ctx.StockMovements.CountAsync(); var sequence=await e.Ctx.DocumentSequences.CountAsync();
        await Should.ThrowAsync<DomainException>(()=>svc.PostAsync(id,new(RefundMethod.CreditBalance,"اختبار")));
        await e.Ctx.SaveChangesAsync(); e.Ctx.ChangeTracker.Clear();
        (await e.Ctx.StockMovements.CountAsync()).ShouldBe(before); (await e.Ctx.DocumentSequences.CountAsync()).ShouldBe(sequence);
        var ret=await e.Ctx.PurchaseReturns.SingleAsync(x=>x.Id==id); ret.Number.ShouldBeNull(); ret.WarehouseId.ShouldBe(other); ret.Status.ShouldBe(DocumentStatus.Draft);
        StockLedger.Replay(await new StockRepository(e.Ctx).GetMovementsAsync(e.Product,e.Warehouse)).QuantityOnHand.ToUnits().ShouldBe(10);
    }
    [Fact]
    public async Task Sales_fractional_returns_across_three_pools_consume_the_source_exact_amount_once()
    {
        await using var e=await SalesPostingTests.Env.CreateAsync(true);
        var supplier=await e.Catalog.CreatePartyAsync("S","مورد",PartyType.Supplier);
        await Buy(e,supplier,e.Warehouse,3,0.01m);
        var source=await e.Draft(3,1); await e.Sales.PostAsync(source,new());
        var line=(await e.Ctx.SalesInvoices.Include(x=>x.Lines).SingleAsync(x=>x.Id==source)).Lines.Single().Id;
        var b=await e.Catalog.CreateWarehouseAsync("ب"); var c=await e.Catalog.CreateWarehouseAsync("ج"); var svc=SalesReturnTests.Service(e);
        foreach(var wh in new[]{b,c,e.Warehouse}) {
            var id=await svc.CreateDraftAsync(new(new(2026,11,27),e.Customer,wh,source,null,[new SalesReturnLineInput(line,e.Product,e.ProductUnit,1,null)]));
            await svc.PostAsync(id,new(RefundMethod.CreditBalance,"اختبار"));
        }
        e.Ctx.ChangeTracker.Clear();
        var rows=await e.Ctx.StockMovements.ToListAsync();
        var receipt=rows.Where(x=>x.MovementType==StockMovementType.SaleReturnReceipt).ToList();
        receipt.Count.ShouldBe(3); receipt.Sum(x=>x.CostAmount!.Value.Piastres).ShouldBe(3);
        receipt.Select(x=>x.WarehouseId).Distinct().Count().ShouldBe(3);
        var totalValue=0L;
        foreach(var wh in new[]{b,c,e.Warehouse}) totalValue+=StockLedger.Replay(await new StockRepository(e.Ctx).GetMovementsAsync(e.Product,wh)).StockValue.Piastres;
        totalValue.ShouldBe(3);
        var extra=await svc.CreateDraftAsync(new(new(2026,11,27),e.Customer,c,source,null,[new SalesReturnLineInput(line,e.Product,e.ProductUnit,0.001m,null)]));
        await Should.ThrowAsync<DomainException>(()=>svc.PostAsync(extra,new(RefundMethod.CreditBalance,"زيادة")));
    }
}
