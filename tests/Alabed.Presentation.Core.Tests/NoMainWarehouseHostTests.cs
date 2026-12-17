using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Alabed.Infrastructure.Persistence;
using Alabed.Presentation.Core.Common;
using Alabed.Presentation.Core.Purchases;
using Alabed.Presentation.Core.Sales;
using Alabed.Presentation.Core.StockCount;
using Alabed.Presentation.Core.Transfers;
using Shouldly;
using Xunit;

public class NoMainWarehouseHostTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Real_host_explicit_mismatch_notice_and_input_use_the_chosen_pool(bool purchaseReturn)
    {
        var file=Path.Combine(Path.GetTempPath(),$"mismatch-{Guid.NewGuid():N}.db");
        try
        {
            using var host=AppHost.Build(file); await AppHost.InitializeDatabaseAsync(host.Services);
            Guid a,b,product,unit,supplier,customer;
            using(var scope=host.Services.CreateScope()) {
                var sp=scope.ServiceProvider; var cat=sp.GetRequiredService<CatalogService>();
                a=await cat.CreateWarehouseAsync("أ"); b=await cat.CreateWarehouseAsync("ب");
                var u=await cat.CreateUnitAsync("قطعة"); product=await cat.CreateProductAsync("P","صنف",u);
                unit=(await sp.GetRequiredService<ICatalogRepository>().GetProductWithUnitsAsync(product))!.Units.Single().Id;
                supplier=await cat.CreatePartyAsync("S","مورد",PartyType.Supplier); customer=await cat.CreatePartyAsync("C","عميل",PartyType.Customer);
            }
            var day=new DateOnly(2026,11,30); var pur=host.Services.GetRequiredService<IPurchaseInvoiceGateway>();
            var source=await pur.PostAsync(new(day,supplier,null,a,null,null,[new InvoiceLineInput(product,unit,10,20)]),0,null);
            await pur.PostAsync(new(day,supplier,null,b,null,null,[new InvoiceLineInput(product,unit,2,5)]),0,null);
            string number=source.Number;
            if(!purchaseReturn) {
                var sales=host.Services.GetRequiredService<ISalesInvoiceGateway>();
                var id=await sales.SaveDraftAsync(new(day,customer,null,a,null,null,[new InvoiceLineInput(product,unit,1,25)]));
                number=(await sales.PostAsync(id,new())).Number;
            }
            Alabed.Presentation.Core.Returns.SalesReturnViewModel vm=purchaseReturn
                ? host.Services.GetRequiredService<Alabed.Presentation.Core.Returns.PurchaseReturnViewModel>()
                : host.Services.GetRequiredService<Alabed.Presentation.Core.Returns.SalesReturnViewModel>();
            await vm.OpenForInvoiceAsync(number); vm.Warehouse.Id.ShouldBe(a);
            vm.Warehouse.Selected=vm.Warehouse.Options.Single(x=>x.Id==b); vm.HasWarehouseMismatch.ShouldBeTrue();
            vm.WarehouseMismatchMessage.ShouldContain("مختلف"); vm.Lines.Single().QuantityText="1"; vm.Reason="اختبار";
            await vm.PostAsync(); vm.IsError.ShouldBeFalse(); vm.IsPosted.ShouldBeTrue(); vm.HasWarehouseMismatch.ShouldBeTrue();
            using var verify=host.Services.CreateScope(); var db=verify.ServiceProvider.GetRequiredService<AlabedDbContext>();
            if(purchaseReturn) (await db.PurchaseReturns.SingleAsync()).WarehouseId.ShouldBe(b);
            else (await db.SalesReturns.SingleAsync()).WarehouseId.ShouldBe(b);
            var count=host.Services.GetRequiredService<IStockCountGateway>();
            (await count.BookQuantityForWarehouseAsync(product,b)).ToUnits().ShouldBe(purchaseReturn?1:3);
            (await count.BookQuantityForWarehouseAsync(product,a)).ToUnits().ShouldBe(purchaseReturn?10:9);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); File.Delete(file); }
    }

    [Fact]
    public async Task Training_no_main_is_reported_as_blocked_without_trial_rows_and_management_stays_usable()
    {
        var file=Path.Combine(Path.GetTempPath(), $"training-{Guid.NewGuid():N}.db");
        var names=file+".txt"; await File.WriteAllTextAsync(names,"header\nصنف أول\nصنف تاني");
        try
        {
            using var host=AppHost.Build(file,training:true); await AppHost.InitializeDatabaseAsync(host.Services);
            using(var scope=host.Services.CreateScope()) {
                var cat=scope.ServiceProvider.GetRequiredService<CatalogService>(); await cat.CreateWarehouseAsync("أ"); await cat.CreateWarehouseAsync("ب");
                await scope.ServiceProvider.GetRequiredService<AlabedDbContext>().Database.ExecuteSqlRawAsync("UPDATE Warehouses SET IsMain=0");
            }
            await AppHost.InitializeDatabaseAsync(host.Services,names);
            host.Services.GetRequiredService<TrainingSeedState>().BlockedByMissingMain.ShouldBeTrue();
            using(var scope=host.Services.CreateScope()) {
                var db=scope.ServiceProvider.GetRequiredService<AlabedDbContext>();
                (await db.Products.CountAsync()).ShouldBe(0); (await db.Warehouses.CountAsync()).ShouldBe(2);
                (await db.PurchaseInvoices.CountAsync()).ShouldBe(0);
            }
            var shell=host.Services.GetRequiredService<Alabed.Presentation.Core.ShellViewModel>();
            shell.TrainingSeedBlocked=true; shell.ShowWarehouseNotice.ShouldBeTrue(); shell.WarehouseUpgradeMessage.ShouldContain("ماتجهزتش");
            shell.ManageWarehousesCommand.Execute(null); shell.CurrentScreen.ShouldBeOfType<StockTransferViewModel>();
            var gateway=host.Services.GetRequiredService<IStockTransferGateway>();
            var rows=await gateway.WarehousesAsync(); await gateway.SetMainWarehouseAsync(rows[1].Id);
            var picker=new WarehouseSelection { Gateway=gateway }; await picker.LoadAsync(); picker.Id.ShouldBe(rows[1].Id);
            picker.Restore(rows[0].Id); await picker.LoadAsync(); picker.Id.ShouldBe(rows[0].Id);
            picker.NewDocument(); await picker.LoadAsync(); picker.Id.ShouldBe(rows[1].Id);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); File.Delete(file); File.Delete(names); }
    }

    [Fact]
    public async Task No_main_requires_choice_refuses_before_any_document_or_stock_and_notice_is_once_per_database()
    {
        var file = Path.Combine(Path.GetTempPath(), $"po66-{Guid.NewGuid():N}.db");
        try
        {
            using var host = AppHost.Build(file); await AppHost.InitializeDatabaseAsync(host.Services);
            Guid a,b,product,unit,supplier;
            using (var scope = host.Services.CreateScope())
            {
                var sp = scope.ServiceProvider; var cat = sp.GetRequiredService<CatalogService>();
                a = await cat.CreateWarehouseAsync("أ"); b = await cat.CreateWarehouseAsync("ب");
                await sp.GetRequiredService<AlabedDbContext>().Database.ExecuteSqlRawAsync("UPDATE Warehouses SET IsMain=0");
                unit = await cat.CreateUnitAsync("قطعة"); product = await cat.CreateProductAsync("P", "صنف", unit);
                unit = (await sp.GetRequiredService<ICatalogRepository>().GetProductWithUnitsAsync(product))!.Units.Single().Id;
                supplier = await cat.CreatePartyAsync("S", "مورد", PartyType.Supplier);
            }
            var picker = new WarehouseSelection { Gateway = host.Services.GetRequiredService<IStockTransferGateway>() };
            await picker.LoadAsync(); picker.Selected.ShouldBeNull(); picker.Id.ShouldBeNull(); picker.Options.Count.ShouldBe(2);
            var notices = host.Services.GetRequiredService<WarehouseUpgradeNotice>();
            (await notices.TakeAsync()).ShouldBeTrue(); (await notices.TakeAsync()).ShouldBeFalse();
            var pur = host.Services.GetRequiredService<IPurchaseInvoiceGateway>();
            var input = new CreatePurchaseInvoiceInput(new DateOnly(2026,11,30), supplier, null, null, null, null,
                [new InvoiceLineInput(product,unit,5,10)]);
            var ex = await Should.ThrowAsync<DomainException>(() => pur.PostAsync(input,0,null)); ex.Message.ShouldContain("اختر المخزن");
            var sale = host.Services.GetRequiredService<ISalesInvoiceGateway>();
            (await sale.CheckCanSellAsync(product)).Ok.ShouldBeFalse();
            await Should.ThrowAsync<DomainException>(() => sale.SaveDraftAsync(new CreateSalesInvoiceInput(input.Date,null,null,null,null,null,input.Lines)));
            var count = host.Services.GetRequiredService<IStockCountGateway>();
            await Should.ThrowAsync<DomainException>(() => count.CreateSessionAsync(input.Date));
            var returnInput=new CreateSalesReturnInput(input.Date,supplier,null,null,null,[new SalesReturnLineInput(null,product,unit,1,null)]);
            var returnOptions=new PostReturnOptions(Alabed.Domain.Entities.Returns.RefundMethod.CreditBalance,"اختبار");
            var salesRefusal=await Should.ThrowAsync<DomainException>(() => host.Services.GetRequiredService<Alabed.Presentation.Core.Returns.ISalesReturnGateway>().CreateAndPostAsync(returnInput,returnOptions));
            salesRefusal.Message.ShouldContain("في المستند"); salesRefusal.Message.ShouldNotContain("افتح");
            var purchaseRefusal=await Should.ThrowAsync<DomainException>(() => host.Services.GetRequiredService<ScopedPurchaseReturnGateway>().CreateAndPostAsync(returnInput,returnOptions));
            purchaseRefusal.Message.ShouldContain("في المستند"); purchaseRefusal.Message.ShouldNotContain("افتح");

            using (var scope = host.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AlabedDbContext>();
                (await db.SalesInvoices.CountAsync()).ShouldBe(0); (await db.PurchaseInvoices.CountAsync()).ShouldBe(0);
                (await db.StockMovements.CountAsync()).ShouldBe(0); (await db.StockCountSessions.CountAsync()).ShouldBe(0);
                (await db.SalesReturns.CountAsync()).ShouldBe(0); (await db.PurchaseReturns.CountAsync()).ShouldBe(0);
                (await db.DocumentSequences.CountAsync()).ShouldBe(0);
            }
            picker.Selected = picker.Options.Single(w=>w.Id==b);
            await pur.PostAsync(input with { WarehouseId=picker.Id },0,null);
            (await count.BookQuantityForWarehouseAsync(product,b)).ToUnits().ShouldBe(5);
            (await count.BookQuantityForWarehouseAsync(product,a)).ToUnits().ShouldBe(0);
            using var verify = host.Services.CreateScope();
            (await verify.ServiceProvider.GetRequiredService<CatalogService>().GetMainWarehouseIdAsync()).ShouldBeNull();
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); File.Delete(file); }
    }

    [Fact]
    public async Task Draft_load_update_post_and_count_keep_stored_warehouse_when_main_changes_or_disappears()
    {
        var file = Path.Combine(Path.GetTempPath(), $"retain-{Guid.NewGuid():N}.db");
        try
        {
            Guid a,b,product,unit,supplier,purchase,sale,countId;
            using (var host = AppHost.Build(file))
            {
                await AppHost.InitializeDatabaseAsync(host.Services);
                using var scope=host.Services.CreateScope(); var sp=scope.ServiceProvider; var cat=sp.GetRequiredService<CatalogService>();
                a=await cat.CreateWarehouseAsync("أ"); b=await cat.CreateWarehouseAsync("ب");
                unit=await cat.CreateUnitAsync("قطعة"); product=await cat.CreateProductAsync("P","صنف",unit);
                unit=(await sp.GetRequiredService<ICatalogRepository>().GetProductWithUnitsAsync(product))!.Units.Single().Id;
                supplier=await cat.CreatePartyAsync("S","مورد",PartyType.Supplier);
                var input=new CreatePurchaseInvoiceInput(new DateOnly(2026,11,30),supplier,null,a,null,null,[new InvoiceLineInput(product,unit,10,5)]);
                var pur=host.Services.GetRequiredService<IPurchaseInvoiceGateway>();
                await pur.PostAsync(input,0,null);
                purchase=await pur.SaveDraftAsync(input);
                sale=await host.Services.GetRequiredService<ISalesInvoiceGateway>().SaveDraftAsync(new(input.Date,null,null,a,null,null,[new InvoiceLineInput(product,unit,1,9)]));
                countId=(await host.Services.GetRequiredService<IStockCountGateway>().CreateSessionForWarehouseAsync(input.Date,a)).Id;
                await cat.SetMainWarehouseAsync(b);
            }
            using (var host=AppHost.Build(file))
            {
                await AppHost.InitializeDatabaseAsync(host.Services);
                using var scope=host.Services.CreateScope(); var db=scope.ServiceProvider.GetRequiredService<AlabedDbContext>();
                await db.Database.ExecuteSqlRawAsync("UPDATE Warehouses SET IsMain=0");
                var pur=host.Services.GetRequiredService<IPurchaseInvoiceGateway>();
                var sales=host.Services.GetRequiredService<ISalesInvoiceGateway>();
                (await pur.GetDraftAsync(purchase)).WarehouseId.ShouldBe(a); (await sales.GetDraftAsync(sale)).WarehouseId.ShouldBe(a);
                var pvm=host.Services.GetRequiredService<PurchaseInvoiceViewModel>(); await pvm.LoadAsync(); await pvm.RefreshDraftsAsync();
                await pvm.OpenDraftAsync(pvm.Drafts.Single()); pvm.BuildInput().WarehouseId.ShouldBe(a);
                var svm=host.Services.GetRequiredService<SalesInvoiceViewModel>(); await svm.RefreshDraftsAsync();
                await svm.OpenDraftAsync(svm.Drafts.Single()); svm.BuildInput().WarehouseId.ShouldBe(a);
                await pur.UpdateDraftAsync(purchase,pvm.BuildInput() with { WarehouseId=null });
                await sales.UpdateDraftAsync(sale,svm.BuildInput() with { WarehouseId=null });
                await pur.PostDraftAsync(purchase,pvm.BuildInput() with { WarehouseId=null },0,null);
                await sales.PostAsync(sale,new PostSalesOptions());
                var salesNumber=(await scope.ServiceProvider.GetRequiredService<ISalesInvoiceRepository>().GetWithLinesAsync(sale))!.Number!;
                var salesReturn=host.Services.GetRequiredService<Alabed.Presentation.Core.Returns.SalesReturnViewModel>();
                await salesReturn.OpenForInvoiceAsync(salesNumber); salesReturn.Warehouse.Id.ShouldBe(a); salesReturn.Warehouse.IsLocked.ShouldBeFalse();
                salesReturn.Lines.Single().QuantityText="1"; salesReturn.Reason="اختبار"; await salesReturn.PostAsync(); salesReturn.IsError.ShouldBeFalse();
                var purchaseNumber=(await scope.ServiceProvider.GetRequiredService<IPurchaseInvoiceRepository>().GetWithLinesAsync(purchase))!.Number!;
                var purchaseReturn=host.Services.GetRequiredService<Alabed.Presentation.Core.Returns.PurchaseReturnViewModel>();
                await purchaseReturn.OpenForInvoiceAsync(purchaseNumber); purchaseReturn.Warehouse.Id.ShouldBe(a); purchaseReturn.Warehouse.IsLocked.ShouldBeFalse();
                purchaseReturn.Lines.Single().QuantityText="1"; purchaseReturn.Reason="اختبار"; await purchaseReturn.PostAsync(); purchaseReturn.IsError.ShouldBeFalse();
                var supplierGateway=host.Services.GetRequiredService<ScopedPurchaseReturnGateway>();
                var sourcePurchase=(await supplierGateway.FindInvoiceAsync(purchaseNumber))!;
                await supplierGateway.CreateAndPostAsync(new CreateSalesReturnInput(new DateOnly(2026,11,30),supplier,null,purchase,null,
                    [new SalesReturnLineInput(sourcePurchase.Lines.Single().LineId,product,unit,1,null)]),new PostReturnOptions(Alabed.Domain.Entities.Returns.RefundMethod.CreditBalance,"وراثة"));
                (await db.PurchaseReturns.AsNoTracking().ToListAsync()).ShouldAllBe(x=>x.WarehouseId==a);


                var count=host.Services.GetRequiredService<IStockCountGateway>(); await count.SetCountAsync(countId,product,Quantity.FromUnits(18)); await count.ApproveAsync(countId);
                (await db.PurchaseInvoices.AsNoTracking().SingleAsync(i=>i.Id==purchase)).WarehouseId.ShouldBe(a);
                (await db.SalesInvoices.AsNoTracking().SingleAsync(i=>i.Id==sale)).WarehouseId.ShouldBe(a);
                (await db.StockCountSessions.AsNoTracking().SingleAsync(i=>i.Id==countId)).WarehouseId.ShouldBe(a);
                (await count.BookQuantityForWarehouseAsync(product,a)).ToUnits().ShouldBe(18);
                (await count.BookQuantityForWarehouseAsync(product,b)).ToUnits().ShouldBe(0);
            }
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); File.Delete(file); }
    }
}
