using Microsoft.Extensions.DependencyInjection;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.Dashboard;
using Shouldly;
using Xunit;

/// <summary>PO-67 regression: the Cairo/UTC boundary defect this file used to characterize is FIXED by schema17.
/// Reproduces Cairo Dec 1 00:05 while UTC is Nov 30 22:05 without depending on the machine clock.</summary>
public class CairoBoundaryTests
{
    private sealed class BoundaryClock : ISystemClock
    {
        public DateTime UtcNow => new(2026,11,30,22,5,0,DateTimeKind.Utc);
        public DateOnly Today => DateOnly.FromDateTime(UtcNow);
    }
    [Fact]
    public async Task Cairo_local_sale_is_in_today_sales_and_same_day_cogs_at_the_utc_boundary()
    {
        var file=Path.Combine(Path.GetTempPath(),$"boundary-{Guid.NewGuid():N}.db");
        try
        {
            using var host=AppHost.Build(file,extra:s=>s.AddSingleton<ISystemClock>(new BoundaryClock()));
            await AppHost.InitializeDatabaseAsync(host.Services);
            using var scope=host.Services.CreateScope(); var sp=scope.ServiceProvider;
            var cat=sp.GetRequiredService<CatalogService>(); var wh=await cat.CreateWarehouseAsync("اختبار");
            var u=await cat.CreateUnitAsync("قطعة"); var p=await cat.CreateProductAsync("P","صنف",u);
            var pu=(await sp.GetRequiredService<ICatalogRepository>().GetProductWithUnitsAsync(p))!.Units.Single().Id;
            var customer=await cat.CreatePartyAsync("C","عميل",PartyType.Customer);
            var localDay=new DateOnly(2026,12,1);
            var supplier=await cat.CreatePartyAsync("S","مورد",PartyType.Supplier);
            var purchases=sp.GetRequiredService<PurchaseInvoiceService>();
            var purchase=await purchases.CreateDraftAsync(new CreatePurchaseInvoiceInput(localDay,supplier,null,wh,null,null,[new InvoiceLineInput(p,pu,10,5)]));
            await purchases.PostAsync(purchase);
            var sales=sp.GetRequiredService<SalesInvoiceService>();
            var id=await sales.CreateDraftAsync(new CreateSalesInvoiceInput(localDay,customer,null,wh,null,null,[new InvoiceLineInput(p,pu,1,250)]));
            await sales.PostAsync(id,new PostSalesOptions());
            var data=await host.Services.GetRequiredService<IDashboardGateway>().GetAsync(5);
            data.TodaySales.Piastres.ShouldBe(25000, "fixed: the Cairo-local sale is today's sale on the Cairo business day even while UTC is still Nov 30");
            (await sp.GetRequiredService<ISalesInvoiceRepository>().GetWithLinesAsync(id))!.Total.Piastres.ShouldBe(25000);
            var report=await host.Services.GetRequiredService<Alabed.Presentation.Core.Reports.IReportsGateway>().RunAsync(Alabed.Presentation.Core.Reports.ReportKind.IncomeStatement,null,localDay,localDay);
            report.Rows.Single(r=>r[0]=="المبيعات")[1].ShouldBe("250.00");
            report.Rows.Single(r=>r[0]=="تكلفة البضاعة المباعة")[1].ShouldBe("5.00", "fixed: movement business date follows the document day, so sale and COGS stay together");

        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); File.Delete(file); }
    }
}
