using Alabed.Domain.Services;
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
public class CrossWarehouseReturnTests
{
    static PurchaseReturnService Pur(SalesPostingTests.Env e)=>new(new PurchaseReturnRepository(e.Ctx),new PurchaseInvoiceRepository(e.Ctx),new CatalogRepository(e.Ctx),new StockRepository(e.Ctx),new DocumentSequenceRepository(e.Ctx),new PartyPaymentRepository(e.Ctx),new SettingsRepository(e.Ctx),new UnitOfWork(e.Ctx),new FixedClock(new(2026,11,27,12,0,0,DateTimeKind.Utc)));
    static async Task<Guid> Buy(SalesPostingTests.Env e,Guid sup,Guid wh,decimal qty,decimal price)
    { var id=await e.Purchase.CreateDraftAsync(new(new(2026,11,27),sup,null,wh,null,null,[new InvoiceLineInput(e.Product,e.ProductUnit,qty,price)]));await e.Purchase.PostAsync(id);return id; }
    [Theory]
    [InlineData(1,1000,0)] [InlineData(2,1000,0)] [InlineData(0.25,500,500)]
    public async Task Purchase_return_uses_source_cost_but_clamps_chosen_pool(decimal qty,long removed,long remaining)
    {
        await using var e=await SalesPostingTests.Env.CreateAsync(true);
        var other=await e.Catalog.CreateWarehouseAsync("آخر");var sup=await e.Catalog.CreatePartyAsync("S","مورد",PartyType.Supplier);
        var source=await Buy(e,sup,e.Warehouse,10,20);await Buy(e,sup,other,2,5);
        var line=(await e.Ctx.PurchaseInvoices.Include(x=>x.Lines).SingleAsync(x=>x.Id==source)).Lines.Single().Id;
        var svc=Pur(e);var id=await svc.CreateDraftAsync(new(new(2026,11,27),sup,other,source,null,[new SalesReturnLineInput(line,e.Product,e.ProductUnit,qty,null)]));
        await svc.PostAsync(id,new(RefundMethod.CreditBalance,"مرتجع"));e.Ctx.ChangeTracker.Clear();
        var movement=await e.Ctx.StockMovements.SingleAsync(x=>x.SourceDocId==id);
        movement.WarehouseId.ShouldBe(other);movement.UnitCost!.Value.Piastres.ShouldBe(2000);movement.CostAmount!.Value.Piastres.ShouldBe(-removed);
        var ret=await e.Ctx.PurchaseReturns.SingleAsync(x=>x.Id==id);ret.WarehouseId.ShouldBe(other);ret.ValuationVariance.Piastres.ShouldBe((long)(qty*2000)-removed);
        StockLedger.Replay(await new StockRepository(e.Ctx).GetMovementsAsync(e.Product,other)).StockValue.Piastres.ShouldBe(remaining);
        StockLedger.Replay(await new StockRepository(e.Ctx).GetMovementsAsync(e.Product,e.Warehouse)).StockValue.Piastres.ShouldBe(20000);
    }
    [Fact]
    public async Task Sales_returns_into_different_warehouses_share_source_layer_without_duplicate_cost()
    {
        await using var e=await SalesPostingTests.Env.CreateAsync(true);var sup=await e.Catalog.CreatePartyAsync("S","مورد",PartyType.Supplier);
        await Buy(e,sup,e.Warehouse,10,5);var source=await e.Draft(2,10);await e.Sales.PostAsync(source,new());
        var line=(await e.Ctx.SalesInvoices.Include(x=>x.Lines).SingleAsync(x=>x.Id==source)).Lines.Single().Id;
        var other=await e.Catalog.CreateWarehouseAsync("آخر");var svc=SalesReturnTests.Service(e);
        foreach(var wh in new[]{other,e.Warehouse})
        {var id=await svc.CreateDraftAsync(new(new(2026,11,27),e.Customer,wh,source,null,[new SalesReturnLineInput(line,e.Product,e.ProductUnit,1,null)]));
         await svc.PostAsync(id,new(RefundMethod.CreditBalance,"مرتجع"));}
        e.Ctx.ChangeTracker.Clear();var rows=await e.Ctx.StockMovements.Where(x=>x.MovementType==StockMovementType.SaleReturnReceipt).ToListAsync();
        rows.Count.ShouldBe(2);rows.Sum(x=>x.CostAmount!.Value.Piastres).ShouldBe(1000);rows.Count(x=>x.WarehouseId==other).ShouldBe(1);
        rows.ShouldAllBe(x=>x.CostLayerId!=null);
    }
}
