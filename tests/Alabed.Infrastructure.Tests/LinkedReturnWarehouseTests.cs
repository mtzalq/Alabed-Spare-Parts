using Alabed.Domain.Entities.Returns;
using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;
namespace Alabed.Infrastructure.Tests;

public class LinkedReturnWarehouseTests
{
    [Theory]
    [InlineData(false,false)] [InlineData(true,false)]
    [InlineData(false,true)] [InlineData(true,true)]
    public async Task Linked_return_inherits_recorded_source_at_creation_and_legacy_post(bool purchase, bool legacy)
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var sup = await e.Catalog.CreatePartyAsync("S", "مورد", PartyType.Supplier);
        var pid = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(new(2026,11,27),sup,null,e.Warehouse,null,null,
            [new InvoiceLineInput(e.Product,e.ProductUnit,10,5)]));
        await e.Purchase.PostAsync(pid);
        var sid = await e.Draft(2,10); await e.Sales.PostAsync(sid,new PostSalesOptions());
        var source = purchase ? pid : sid;
        var line = purchase ? (await e.Ctx.PurchaseInvoices.Include(x=>x.Lines).SingleAsync(x=>x.Id==pid)).Lines.Single().Id
            : (await e.Ctx.SalesInvoices.Include(x=>x.Lines).SingleAsync(x=>x.Id==sid)).Lines.Single().Id;
        var sales = SalesReturnTests.Service(e);
        var pur = new PurchaseReturnService(new PurchaseReturnRepository(e.Ctx),new PurchaseInvoiceRepository(e.Ctx),new CatalogRepository(e.Ctx),
            new StockRepository(e.Ctx),new DocumentSequenceRepository(e.Ctx),new PartyPaymentRepository(e.Ctx),new SettingsRepository(e.Ctx),new UnitOfWork(e.Ctx),new FixedClock(new(2026,11,27,12,0,0,DateTimeKind.Utc)));
        var lines = new List<SalesReturnLineInput>{new(line,e.Product,e.ProductUnit,1,null)};
        var id = purchase ? await pur.CreateDraftAsync(new(new(2026,11,27),sup,null,source,null,lines))
            : await sales.CreateDraftAsync(new(new(2026,11,27),e.Customer,null,source,null,lines));
        if(purchase) (await e.Ctx.PurchaseReturns.SingleAsync(x=>x.Id==id)).WarehouseId.ShouldBe(e.Warehouse);
        else (await e.Ctx.SalesReturns.SingleAsync(x=>x.Id==id)).WarehouseId.ShouldBe(e.Warehouse);
        if(legacy)
        {
            if(purchase) await e.Ctx.Database.ExecuteSqlInterpolatedAsync($"UPDATE PurchaseReturns SET WarehouseId=NULL WHERE Id={id}");
            else await e.Ctx.Database.ExecuteSqlInterpolatedAsync($"UPDATE SalesReturns SET WarehouseId=NULL WHERE Id={id}");
            e.Ctx.ChangeTracker.Clear();
        }
        var options = new PostReturnOptions(RefundMethod.CreditBalance,"مرتجع");
        if(purchase) await pur.PostAsync(id,options); else await sales.PostAsync(id,options);
        e.Ctx.ChangeTracker.Clear();
        if(purchase) (await e.Ctx.PurchaseReturns.SingleAsync(x=>x.Id==id)).WarehouseId.ShouldBe(e.Warehouse);
        else (await e.Ctx.SalesReturns.SingleAsync(x=>x.Id==id)).WarehouseId.ShouldBe(e.Warehouse);
        (await e.Ctx.StockMovements.Where(x=>x.SourceDocId==id).ToListAsync()).ShouldSatisfyAllConditions(
            rows=>rows.Count.ShouldBeGreaterThan(0),rows=>rows.ShouldAllBe(x=>x.WarehouseId==e.Warehouse));
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Linked_source_without_recorded_warehouse_refuses_without_writes(bool purchase)
    {
        await using var e=await SalesPostingTests.Env.CreateAsync(false);
        var sup=await e.Catalog.CreatePartyAsync("S","مورد",PartyType.Supplier);
        var pid=await e.Purchase.CreateDraftAsync(new(new(2026,11,27),sup,null,e.Warehouse,null,null,[new InvoiceLineInput(e.Product,e.ProductUnit,10,5)]));
        await e.Purchase.PostAsync(pid);
        var sid=await e.Draft(2,10); await e.Sales.PostAsync(sid,new PostSalesOptions());
        var source=purchase?pid:sid;
        var line=purchase?(await e.Ctx.PurchaseInvoices.Include(x=>x.Lines).SingleAsync(x=>x.Id==pid)).Lines.Single().Id
            :(await e.Ctx.SalesInvoices.Include(x=>x.Lines).SingleAsync(x=>x.Id==sid)).Lines.Single().Id;
        if(purchase) await e.Ctx.Database.ExecuteSqlInterpolatedAsync($"UPDATE PurchaseInvoices SET WarehouseId=NULL WHERE Id={source}");
        else await e.Ctx.Database.ExecuteSqlInterpolatedAsync($"UPDATE SalesInvoices SET WarehouseId=NULL WHERE Id={source}");
        e.Ctx.ChangeTracker.Clear(); await e.Settings.SetTrackInventoryAsync(true);
        var sales=SalesReturnTests.Service(e);
        var pur=new PurchaseReturnService(new PurchaseReturnRepository(e.Ctx),new PurchaseInvoiceRepository(e.Ctx),new CatalogRepository(e.Ctx),
            new StockRepository(e.Ctx),new DocumentSequenceRepository(e.Ctx),new PartyPaymentRepository(e.Ctx),new SettingsRepository(e.Ctx),new UnitOfWork(e.Ctx),new FixedClock(new(2026,11,27,12,0,0,DateTimeKind.Utc)));
        var lines=new List<SalesReturnLineInput>{new(line,e.Product,e.ProductUnit,1,null)};
        var id=purchase?await pur.CreateDraftAsync(new(new(2026,11,27),sup,null,source,null,lines))
            :await sales.CreateDraftAsync(new(new(2026,11,27),e.Customer,null,source,null,lines));
        var before=await e.Ctx.StockMovements.CountAsync();
        var options=new PostReturnOptions(RefundMethod.CreditBalance,"مرتجع");
        await Should.ThrowAsync<DomainException>(async()=>{if(purchase) await pur.PostAsync(id,options);else await sales.PostAsync(id,options);});
        // Force a caller save to detect pending mutation leakage as well as database writes.
        await e.Ctx.SaveChangesAsync(); e.Ctx.ChangeTracker.Clear();
        (await e.Ctx.StockMovements.CountAsync()).ShouldBe(before);
        if(purchase) {var ret=await e.Ctx.PurchaseReturns.SingleAsync(x=>x.Id==id);ret.Status.ShouldBe(DocumentStatus.Draft);ret.Number.ShouldBeNull();ret.WarehouseId.ShouldBeNull();}
        else {var ret=await e.Ctx.SalesReturns.SingleAsync(x=>x.Id==id);ret.Status.ShouldBe(DocumentStatus.Draft);ret.Number.ShouldBeNull();ret.WarehouseId.ShouldBeNull();}
    }

}
