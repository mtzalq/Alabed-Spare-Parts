using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Settings;
using Alabed.Infrastructure.Persistence;
using Alabed.Presentation.Core.Dashboard;
using Alabed.Presentation.Core.Purchases;
using Alabed.Presentation.Core.Reports;
using Alabed.Presentation.Core.Sales;
using Shouldly;
using Xunit;

public class Schema17UiHostTests
{
    public sealed class Clock : ISystemClock
    {
        public DateTime UtcNow { get; set; } = new(2026,11,30,22,5,0,DateTimeKind.Utc);
        public DateOnly Today => DateOnly.FromDateTime(UtcNow);
    }
    [Fact]
    public async Task Variance_history_and_unknown_legacy_attribution_survive_ui_and_exports_even_when_net_is_zero()
    {
        var file=Path.Combine(Path.GetTempPath(),$"variance-ui-{Guid.NewGuid():N}.db");
        try {
            var clock=new Clock { UtcNow=new(2026,11,27,10,0,0,DateTimeKind.Utc) };
            using var host=AppHost.Build(file,s=>s.AddSingleton<ISystemClock>(clock)); await AppHost.InitializeDatabaseAsync(host.Services);
            Guid source,product,unit,supplier,other,ret;
            using(var scope=host.Services.CreateScope()) {
                var sp=scope.ServiceProvider; var cat=sp.GetRequiredService<CatalogService>();
                var a=await cat.CreateWarehouseAsync("أ"); other=await cat.CreateWarehouseAsync("ب");
                var u=await cat.CreateUnitAsync("قطعة"); product=await cat.CreateProductAsync("P","صنف",u);
                unit=(await sp.GetRequiredService<ICatalogRepository>().GetProductWithUnitsAsync(product))!.Units.Single().Id;
                supplier=await cat.CreatePartyAsync("S","مورد",PartyType.Supplier);
                var purchase=sp.GetRequiredService<PurchaseInvoiceService>();
                source=await purchase.CreateDraftAsync(new(new(2026,11,27),supplier,null,a,null,null,[new InvoiceLineInput(product,unit,10,20)])); await purchase.PostAsync(source);
                var stock=await purchase.CreateDraftAsync(new(new(2026,11,27),supplier,null,other,null,null,[new InvoiceLineInput(product,unit,2,5)])); await purchase.PostAsync(stock);
                var line=(await sp.GetRequiredService<IPurchaseInvoiceRepository>().GetWithLinesAsync(source))!.Lines.Single().Id;
                var returns=sp.GetRequiredService<PurchaseReturnService>();
                ret=await returns.CreateDraftAsync(new(new(2026,11,27),supplier,other,source,null,[new SalesReturnLineInput(line,product,unit,1,null)]));
                await returns.PostAsync(ret,new(Alabed.Domain.Entities.Returns.RefundMethod.CreditBalance,"اختبار"));
            }
            clock.UtcNow=new(2026,11,30,22,5,0,DateTimeKind.Utc);
            using(var scope=host.Services.CreateScope()) await scope.ServiceProvider.GetRequiredService<PurchaseReturnService>().VoidAsync(ret,"اختبار");
            var gateway=host.Services.GetRequiredService<IReportsGateway>();
            var table=await gateway.RunAsync(ReportKind.SalesProfit,null,new(2026,11,27),new(2026,12,1));
            var history=table.Histories!.Single(s=>s.Title.Contains("فروق تقييم")).Rows;
            // Premise change (stage 8 item 10): a negative money text now starts with an LRM so the minus stays left of the
            // digits inside RTL text. The CSV export is unchanged (it writes its own number).
            history.Count.ShouldBe(2); history.ShouldContain(r=>r.Effect=="إلغاء" && r.AmountText=="\u200E-10.00");
            history.ShouldContain(r=>r.DateText=="27/11/2026" && r.AmountText=="10.00");
            var csv=System.Text.Encoding.UTF8.GetString(await gateway.ExportAsync(ReportKind.SalesProfit,null,new(2026,11,27),new(2026,12,1),false));
            csv.ShouldContain("-10.00"); csv.ShouldContain("27/11/2026"); csv.ShouldContain("01/12/2026");
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); File.Delete(file); }
    }

    [Fact]
    public async Task Configured_zone_controls_screen_defaults_and_trial_seed_instead_of_device_zone()
    {
        var file=Path.Combine(Path.GetTempPath(),$"zone-ui-{Guid.NewGuid():N}.db");
        var names=file+".txt"; await File.WriteAllTextAsync(names,"header\n"+string.Join('\n',Enumerable.Range(1,40).Select(i=>"صنف "+i)));
        try
        {
            var clock=new Clock(); using var host=AppHost.Build(file,s=>s.AddSingleton<ISystemClock>(clock));
            await AppHost.InitializeDatabaseAsync(host.Services);
            using(var scope=host.Services.CreateScope()) {
                var sp=scope.ServiceProvider; await sp.GetRequiredService<ISettingsRepository>().SetAsync(new AppSetting(AppSetting.BusinessTimeZoneKey,"Asia/Tokyo"));
                await sp.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
            }
            await AppHost.InitializeDatabaseAsync(host.Services,names);
            host.Services.GetRequiredService<SalesInvoiceViewModel>().Date.ShouldBe(new DateOnly(2026,12,1));
            var purchase=host.Services.GetRequiredService<PurchaseInvoiceViewModel>(); await purchase.LoadAsync(); purchase.DateText.ShouldBe("01/12/2026"); purchase.TimeText.ShouldBe("7:05 ص");
            var report=host.Services.GetRequiredService<ReportsViewModel>(); await report.LoadAsync(); report.ToText.ShouldBe("01/12/2026");
            using var verify=host.Services.CreateScope(); var db=verify.ServiceProvider.GetRequiredService<AlabedDbContext>();
            var invoices=await db.PurchaseInvoices.ToListAsync(); invoices.ShouldNotBeEmpty();
            invoices.Min(x=>x.Date).ShouldBe(new DateOnly(2026,11,6)); invoices.Max(x=>x.Date).ShouldBe(new DateOnly(2026,11,28));
            (await verify.ServiceProvider.GetRequiredService<BusinessDateService>().TodayAsync()).ShouldBe(new DateOnly(2026,12,1));
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); File.Delete(file); File.Delete(names); }
    }

    [Fact]
    public async Task Dashboard_reports_and_exports_keep_visible_original_and_cancellation_rows_with_business_dates()
    {
        var file=Path.Combine(Path.GetTempPath(),$"history-ui-{Guid.NewGuid():N}.db");
        try
        {
            var clock=new Clock(); using var host=AppHost.Build(file,s=>s.AddSingleton<ISystemClock>(clock)); await AppHost.InitializeDatabaseAsync(host.Services);
            Guid product,unit,customer,supplier,wh,sale;
            using(var scope=host.Services.CreateScope()) {
                var sp=scope.ServiceProvider; var cat=sp.GetRequiredService<CatalogService>();
                wh=await cat.CreateWarehouseAsync("اختبار"); var u=await cat.CreateUnitAsync("قطعة"); product=await cat.CreateProductAsync("P","صنف",u);
                unit=(await sp.GetRequiredService<ICatalogRepository>().GetProductWithUnitsAsync(product))!.Units.Single().Id;
                customer=await cat.CreatePartyAsync("C","عميل",PartyType.Customer); supplier=await cat.CreatePartyAsync("S","مورد",PartyType.Supplier);
                var day=new DateOnly(2026,12,1); var purchases=sp.GetRequiredService<PurchaseInvoiceService>();
                var buy=await purchases.CreateDraftAsync(new(day,supplier,null,wh,null,null,[new InvoiceLineInput(product,unit,10,5)])); await purchases.PostAsync(buy);
                var sales=sp.GetRequiredService<SalesInvoiceService>(); sale=await sales.CreateDraftAsync(new(day,customer,null,wh,null,null,[new InvoiceLineInput(product,unit,1,10)])); await sales.PostAsync(sale,new());
                await sales.VoidAsync(sale,"اختبار");
            }
            var dashboard=host.Services.GetRequiredService<DashboardViewModel>(); await dashboard.LoadAsync();
            dashboard.SalesHistory.Count.ShouldBe(2); dashboard.SalesHistory.ShouldContain(x=>x.Effect=="إلغاء");
            var gateway=host.Services.GetRequiredService<IReportsGateway>();
            foreach(var kind in new[]{ReportKind.IncomeStatement,ReportKind.SalesProfit,ReportKind.TopItems}) {
                var table=await gateway.RunAsync(kind,null,new(2026,12,1),new(2026,12,1));
                table.Histories.ShouldNotBeNull(); var rows=table.Histories.SelectMany(x=>x.Rows).ToList();
                rows.Count.ShouldBe(2); rows.ShouldContain(x=>x.Effect=="إلغاء"); rows.ShouldAllBe(x=>x.DateText=="01/12/2026");
                var csv=System.Text.Encoding.UTF8.GetString(await gateway.ExportAsync(kind,null,new(2026,12,1),new(2026,12,1),false));
                csv.ShouldContain("إلغاء"); csv.ShouldContain("01/12/2026");
            }
            var movements=await host.Services.GetRequiredService<Alabed.Presentation.Core.Products.IProductCardGateway>().MovementsAsync("P");
            movements.ShouldNotBeEmpty(); movements.ShouldContain(x=>x.IsCancellation==true && x.TypeText=="إلغاء فاتورة بيع"); movements.ShouldAllBe(x=>x.BusinessDate==new DateOnly(2026,12,1));
            using var legacyScope=host.Services.CreateScope();
            await legacyScope.ServiceProvider.GetRequiredService<AlabedDbContext>().Database.ExecuteSqlRawAsync("UPDATE StockMovements SET BusinessDate=NULL");
            var approximate=await gateway.RunAsync(ReportKind.IncomeStatement,null,new(2026,12,1),new(2026,12,1));
            approximate.Warnings.ShouldNotBeNull().ShouldContain(w=>w.Contains("تقريبي"));
            await dashboard.LoadAsync(); dashboard.Alerts.ShouldContain(w=>w.Contains("تقريبي"));
            var legacy=await host.Services.GetRequiredService<Alabed.Presentation.Core.Products.IProductCardGateway>().MovementsAsync("P");
            legacy.ShouldAllBe(x=>x.ApproximateBusinessDate); legacy.ShouldAllBe(x=>x.DateText.Contains("تقريبي"));

        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); File.Delete(file); }
    }
}
