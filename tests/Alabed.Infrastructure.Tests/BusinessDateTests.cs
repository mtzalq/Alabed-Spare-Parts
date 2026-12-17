using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Payments;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>PO-67: the business day is the date of a UTC instant in the configured business zone (default Africa/Cairo).
/// Frozen clocks sit on both sides of Cairo midnight, never mid-day.</summary>
public class BusinessDateTests
{
    private static readonly DateTime BeforeMidnightWinter = new(2026, 11, 30, 21, 59, 59, DateTimeKind.Utc);   // 23:59:59 Cairo, UTC+2
    private static readonly DateTime AfterMidnightWinter = new(2026, 11, 30, 22, 0, 0, DateTimeKind.Utc);     // 00:00:00 Dec 1 Cairo
    private static readonly DateTime BeforeMidnightSummer = new(2026, 7, 1, 20, 59, 59, DateTimeKind.Utc);    // 23:59:59 Cairo, UTC+3
    private static readonly DateTime AfterMidnightSummer = new(2026, 7, 1, 21, 0, 0, DateTimeKind.Utc);       // 00:00:00 Jul 2 Cairo

    [Fact]
    public void Cairo_midnight_is_the_boundary_in_winter_and_in_summer_time()
    {
        var cairo = BusinessDateService.ResolveZone("Africa/Cairo");
        BusinessDateService.DateOf(BeforeMidnightWinter, cairo).ShouldBe(new DateOnly(2026, 11, 30));
        BusinessDateService.DateOf(AfterMidnightWinter, cairo).ShouldBe(new DateOnly(2026, 12, 1));
        BusinessDateService.DateOf(BeforeMidnightSummer, cairo).ShouldBe(new DateOnly(2026, 7, 1));
        BusinessDateService.DateOf(AfterMidnightSummer, cairo).ShouldBe(new DateOnly(2026, 7, 2));
        // the UTC date is NOT the business date
        DateOnly.FromDateTime(AfterMidnightWinter).ShouldBe(new DateOnly(2026, 11, 30));
    }

    private sealed class Env : IAsyncDisposable
    {
        public Microsoft.Data.Sqlite.SqliteConnection Conn = new("Data Source=:memory:");
        public AlabedDbContext Ctx = null!; public FixedClock Clock = new(new DateTime(2026, 11, 27, 10, 0, 0, DateTimeKind.Utc));
        public CatalogService Catalog = null!; public SettingsService Settings = null!; public SalesInvoiceService Sales = null!;
        public PurchaseInvoiceService Purchase = null!; public ChequeService Cheques = null!; public DashboardService Dashboard = null!;
        public ReportsService Reports = null!; public Guid Product, Unit, Warehouse, Customer;
        public static async Task<Env> CreateAsync()
        {
            var e = new Env(); e.Conn.Open();
            var c = e.Ctx = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(e.Conn).Options);
            c.Database.EnsureCreated();
            ICatalogRepository cat = new CatalogRepository(c); ISettingsRepository set = new SettingsRepository(c); IUnitOfWork uow = new UnitOfWork(c);
            var seq = new DocumentSequenceRepository(c); var stock = new StockRepository(c); var sales = new SalesInvoiceRepository(c);
            var pur = new PurchaseInvoiceRepository(c); var pays = new PartyPaymentRepository(c); var chq = new ChequeRepository(c); var exp = new ExpenseRepository(c);
            var business = new BusinessDateService(e.Clock, set);
            e.Catalog = new CatalogService(cat, uow); e.Settings = new SettingsService(set, uow);
            e.Sales = new SalesInvoiceService(sales, pur, cat, stock, seq, pays, set, uow, e.Clock);
            e.Purchase = new PurchaseInvoiceService(pur, cat, stock, seq, set, uow, e.Clock);
            var paySvc = new PaymentService(pays, sales, pur, seq, uow, e.Clock);
            e.Cheques = new ChequeService(chq, cat, paySvc, uow, e.Clock, null, business);
            var ledger = new PartyLedgerService(cat, sales, pur, pays);
            e.Reports = new ReportsService(cat, sales, pur, pays, exp, chq, stock, ledger, businessDate: business);
            var treasury = new TreasuryJournalService(pays, exp);
            e.Dashboard = new DashboardService(cat, sales, pays, chq, treasury, e.Reports, e.Clock, business);
            var unitId = await e.Catalog.CreateUnitAsync("قطعة");
            e.Warehouse = await e.Catalog.CreateWarehouseAsync("الرئيسي");
            e.Customer = await e.Catalog.CreatePartyAsync("C1", "عميل", PartyType.Customer);
            e.Product = await e.Catalog.CreateProductAsync("P1", "بلية", unitId);
            var unit = e.Unit = (await cat.GetProductWithUnitsAsync(e.Product))!.Units.First().Id;   // the product-unit id lines use
            var sup = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
            await e.Purchase.PostAsync(await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(new DateOnly(2026, 11, 27), sup, null, e.Warehouse, null, null,
                [new InvoiceLineInput(e.Product, unit, 10m, 5m)])));
            return e;
        }
        public async ValueTask DisposeAsync() { await Ctx.DisposeAsync(); await Conn.DisposeAsync(); }
    }

    /// <summary>The WPF repro: a sale dated Dec 1 (Cairo) posted at 22:05 UTC on Nov 30.</summary>
    private static async Task PostCairoDec1SaleAsync(Env e)
    {
        e.Clock.UtcNow = new DateTime(2026, 11, 30, 22, 5, 0, DateTimeKind.Utc);
        var id = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(new DateOnly(2026, 12, 1), e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.Unit, 1m, 250m)]));
        await e.Sales.PostAsync(id, new PostSalesOptions());
    }

    [Fact]
    public async Task Dashboard_today_and_report_cogs_follow_the_cairo_business_day_across_midnight()
    {
        await using var e = await Env.CreateAsync();
        await PostCairoDec1SaleAsync(e);
        // after Cairo midnight: today = Dec 1, the sale (dated Dec 1) is in today's tile, and its COGS is in Dec 1
        (await e.Dashboard.GetAsync()).TodaySales.Piastres.ShouldBe(25000);
        var dec1 = await e.Reports.GetSalesAndProfitAsync(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 1));
        dec1.TotalRevenue.Piastres.ShouldBe(25000); dec1.TotalCost.Piastres.ShouldBe(500);
        var nov30 = await e.Reports.GetSalesAndProfitAsync(new DateOnly(2026, 11, 30), new DateOnly(2026, 11, 30));
        nov30.TotalCost.Piastres.ShouldBe(0, "the movement belongs to Dec 1 Cairo, not to the UTC date Nov 30");
        // one second before Cairo midnight the business day is still Nov 30
        e.Clock.UtcNow = BeforeMidnightWinter;
        (await e.Dashboard.GetAsync()).Date.ShouldBe(new DateOnly(2026, 11, 30));
        (await e.Dashboard.GetAsync()).TodaySales.Piastres.ShouldBe(0);
    }

    [Fact]
    public async Task Cheque_due_soon_uses_the_business_day_at_the_boundary()
    {
        await using var e = await Env.CreateAsync();
        await e.Cheques.RecordAsync(ChequeDirection.Incoming, e.Customer, "1", "بنك", new DateOnly(2026, 11, 30), 100m);   // due Nov 30
        e.Clock.UtcNow = BeforeMidnightWinter;                                         // Nov 30 Cairo: due today, not yet overdue
        (await e.Cheques.GetDueSoonAsync(0)).Count.ShouldBe(1);
        e.Clock.UtcNow = AfterMidnightWinter;                                          // Dec 1 Cairo: dueBefore Dec 1 still includes Nov 30 (overdue first)
        (await e.Cheques.GetDueSoonAsync(0)).Count.ShouldBe(1);
        await e.Cheques.RecordAsync(ChequeDirection.Incoming, e.Customer, "2", "بنك", new DateOnly(2026, 12, 1), 50m);       // due Dec 1
        e.Clock.UtcNow = BeforeMidnightWinter;                                         // today is Nov 30: Dec 1 is not due within 0 days
        (await e.Cheques.GetDueSoonAsync(0)).Select(c => c.DueDate).ShouldBe([new DateOnly(2026, 11, 30)]);
        e.Clock.UtcNow = AfterMidnightWinter;                                          // today is Dec 1: both
        (await e.Cheques.GetDueSoonAsync(0)).Count.ShouldBe(2);
    }

    [Fact]
    public async Task The_zone_is_an_explicit_setting_with_a_cairo_default_and_an_unknown_id_is_refused()
    {
        await using var e = await Env.CreateAsync();
        (await e.Settings.BusinessTimeZoneIdAsync()).ShouldBe("Africa/Cairo");
        var business = new BusinessDateService(e.Clock, new SettingsRepository(e.Ctx));
        e.Clock.UtcNow = new DateTime(2026, 11, 30, 21, 30, 0, DateTimeKind.Utc);       // 23:30 Cairo Nov 30, 00:30 Dec 1 in Riyadh (UTC+3)
        (await business.TodayAsync()).ShouldBe(new DateOnly(2026, 11, 30));
        await e.Settings.SetBusinessTimeZoneAsync("Asia/Riyadh");
        (await business.TodayAsync()).ShouldBe(new DateOnly(2026, 12, 1));              // the setting, not the device, decides
        var ex = await Should.ThrowAsync<DomainException>(() => e.Settings.SetBusinessTimeZoneAsync("Mars/Olympus"));
        ex.Message.ShouldContain("مش معروفة");
        (await e.Settings.BusinessTimeZoneIdAsync()).ShouldBe("Asia/Riyadh", "a refused id leaves the stored zone alone");
    }
    [Fact]
    public async Task Backdated_sale_keeps_its_entered_day_after_posting_and_zone_change()
    {
        await using var e=await Env.CreateAsync();
        e.Clock.UtcNow=AfterMidnightWinter;
        var day=new DateOnly(2026,11,27);
        var id=await e.Sales.CreateDraftAsync(new(day,e.Customer,null,e.Warehouse,null,null,[new InvoiceLineInput(e.Product,e.Unit,1,250)]));
        await e.Sales.PostAsync(id,new());
        e.Ctx.ChangeTracker.Clear();
        (await e.Ctx.StockMovements.SingleAsync(x=>x.SourceDocId==id)).BusinessDate.ShouldBe(day);
        (await e.Dashboard.GetAsync()).TodaySales.Piastres.ShouldBe(0);
        (await e.Reports.GetIncomeStatementAsync(day,day)).CostOfGoodsSold.Piastres.ShouldBe(500);
        (await e.Reports.GetIncomeStatementAsync(new(2026,12,1),new(2026,12,1))).CostOfGoodsSold.Piastres.ShouldBe(0);
        await e.Settings.SetBusinessTimeZoneAsync("Pacific/Honolulu");
        var report=await e.Reports.GetIncomeStatementAsync(day,day);
        report.CostOfGoodsSold.Piastres.ShouldBe(500);report.ApproximateBusinessDateRows.ShouldBe(0);
    }
    [Fact]
    public async Task Legacy_instant_only_cost_is_explicitly_approximate_and_not_persisted_as_truth()
    {
        await using var e=await Env.CreateAsync();await PostCairoDec1SaleAsync(e);
        await e.Ctx.Database.ExecuteSqlRawAsync("UPDATE StockMovements SET BusinessDate=NULL");e.Ctx.ChangeTracker.Clear();
        var report=await e.Reports.GetIncomeStatementAsync(new(2026,12,1),new(2026,12,1));
        report.CostOfGoodsSold.Piastres.ShouldBe(500);report.ApproximateBusinessDateRows.ShouldBe(1);
        (await e.Ctx.StockMovements.ToListAsync()).ShouldAllBe(x=>x.BusinessDate==null);
    }
    [Fact]
    public async Task Entered_wall_clock_is_preserved_but_missing_time_defaults_to_the_business_zone()
    {
        await using var e=await Env.CreateAsync();e.Clock.UtcNow=AfterMidnightWinter;
        await e.Settings.SetBusinessTimeZoneAsync("Asia/Riyadh");
        var first=await e.Sales.CreateDraftAsync(new(new(2026,11,27),e.Customer,null,e.Warehouse,null,null,[new InvoiceLineInput(e.Product,e.Unit,1,250)]));
        (await e.Ctx.SalesInvoices.SingleAsync(x=>x.Id==first)).TimeUtc.ShouldBe(new TimeOnly(1,0));
        var picked=new TimeOnly(23,45);
        DocumentTime.ToUtc(new(2026,11,27),picked,e.Clock.UtcNow,BusinessDateService.ResolveZone("Asia/Riyadh")).ShouldBe(picked);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Void_keeps_original_day_and_visible_negative_event_on_actual_business_day(bool sameDay)
    {
        await using var e=await Env.CreateAsync();var originalDay=new DateOnly(2026,11,27);
        var id=await e.Sales.CreateDraftAsync(new(originalDay,e.Customer,null,e.Warehouse,null,null,[new InvoiceLineInput(e.Product,e.Unit,1,250)]));
        await e.Sales.PostAsync(id,new());
        e.Clock.UtcNow=sameDay?new DateTime(2026,11,27,15,0,0,DateTimeKind.Utc):AfterMidnightWinter;
        await e.Sales.VoidAsync(id,"خطأ");e.Ctx.ChangeTracker.Clear();
        var voidDay=sameDay?originalDay:new DateOnly(2026,12,1);
        var invoice=await e.Ctx.SalesInvoices.SingleAsync(x=>x.Id==id);invoice.VoidBusinessDate.ShouldBe(voidDay);
        var original=await e.Reports.GetIncomeStatementAsync(originalDay,originalDay);
        original.Revenue.Piastres.ShouldBe(sameDay?0:25000);original.CostOfGoodsSold.Piastres.ShouldBe(sameDay?0:500);
        var cancel=await e.Reports.GetIncomeStatementAsync(voidDay,voidDay);
        cancel.Revenue.Piastres.ShouldBe(sameDay?0:-25000);cancel.CostOfGoodsSold.Piastres.ShouldBe(sameDay?0:-500);
        (await e.Dashboard.GetAsync()).TodaySales.Piastres.ShouldBe(sameDay?0:-25000);
        (await e.Dashboard.GetAsync()).SalesHistory!.Count(r=>r.IsCancellation).ShouldBe(1);
        var originalProfit=await e.Reports.GetSalesAndProfitAsync(originalDay,originalDay);
        originalProfit.TotalRevenue.Piastres.ShouldBe(sameDay?0:25000);originalProfit.TotalCost.Piastres.ShouldBe(sameDay?0:500);
        var cancelledProfit=await e.Reports.GetSalesAndProfitAsync(voidDay,voidDay);
        cancelledProfit.TotalRevenue.Piastres.ShouldBe(sameDay?0:-25000);cancelledProfit.TotalCost.Piastres.ShouldBe(sameDay?0:-500);
        cancelledProfit.RevenueHistory!.Count(r=>r.IsCancellation).ShouldBe(1);
        (await e.Reports.GetTopItemsWithHistoryAsync(voidDay,voidDay)).RevenueHistory.Count(r=>r.IsCancellation).ShouldBe(1);
        var whole=await e.Reports.GetIncomeStatementAsync(originalDay,voidDay);
        whole.Revenue.Piastres.ShouldBe(0);whole.CostOfGoodsSold.Piastres.ShouldBe(0);
        whole.RevenueHistory!.Count.ShouldBe(2);whole.RevenueHistory.Count(r=>r.IsCancellation).ShouldBe(1);whole.RevenueHistory.ShouldAllBe(r=>r.IsVoided);
        await e.Settings.SetBusinessTimeZoneAsync("Pacific/Honolulu");
        (await e.Reports.GetIncomeStatementAsync(voidDay,voidDay)).Revenue.Piastres.ShouldBe(sameDay?0:-25000);
        (await e.Ctx.StockMovements.Where(x=>x.SourceDocId==id).ToListAsync()).Count(x=>x.BusinessDate==voidDay).ShouldBe(sameDay?2:1);
    }

    [Fact]
    public async Task Purchase_variance_cancellation_keeps_both_days_and_event_rows()
    {
        await using var e=await Env.CreateAsync();var other=await e.Catalog.CreateWarehouseAsync("آخر");
        var sup=await e.Catalog.CreatePartyAsync("S2","مورد2",PartyType.Supplier);
        async Task<Guid> Buy(Guid wh,decimal qty,decimal cost)
        {var id=await e.Purchase.CreateDraftAsync(new(new(2026,11,27),sup,null,wh,null,null,[new InvoiceLineInput(e.Product,e.Unit,qty,cost)]));await e.Purchase.PostAsync(id);return id;}
        var source=await Buy(e.Warehouse,10,20);await Buy(other,2,5);
        var line=(await e.Ctx.PurchaseInvoices.Include(x=>x.Lines).SingleAsync(x=>x.Id==source)).Lines.Single().Id;
        var svc=new PurchaseReturnService(new PurchaseReturnRepository(e.Ctx),new PurchaseInvoiceRepository(e.Ctx),new CatalogRepository(e.Ctx),new StockRepository(e.Ctx),new DocumentSequenceRepository(e.Ctx),new PartyPaymentRepository(e.Ctx),new SettingsRepository(e.Ctx),new UnitOfWork(e.Ctx),e.Clock);
        var rid=await svc.CreateDraftAsync(new(new(2026,11,27),sup,other,source,null,[new SalesReturnLineInput(line,e.Product,e.Unit,1,null)]));
        await svc.PostAsync(rid,new(Alabed.Domain.Entities.Returns.RefundMethod.CreditBalance,"مرتجع"));e.Clock.UtcNow=AfterMidnightWinter;
        await svc.VoidAsync(rid,"خطأ");e.Ctx.ChangeTracker.Clear();
        var c=e.Ctx;var cat=new CatalogRepository(c);var sales=new SalesInvoiceRepository(c);var pur=new PurchaseInvoiceRepository(c);var pays=new PartyPaymentRepository(c);
        var reportSvc=new ReportsService(cat,sales,pur,pays,new ExpenseRepository(c),new ChequeRepository(c),new StockRepository(c),new PartyLedgerService(cat,sales,pur,pays),purchaseReturns:new PurchaseReturnRepository(c),businessDate:new BusinessDateService(e.Clock,new SettingsRepository(c)));
        var orig=await reportSvc.GetSalesAndProfitAsync(new(2026,11,27),new(2026,11,27));orig.PurchaseReturnValuationVariance.Piastres.ShouldBe(1000);
        var cancel=await reportSvc.GetSalesAndProfitAsync(new(2026,12,1),new(2026,12,1));cancel.PurchaseReturnValuationVariance.Piastres.ShouldBe(-1000);cancel.PurchaseReturnVarianceHistory!.Single().IsCancellation.ShouldBeTrue();
        (await reportSvc.GetSalesAndProfitAsync(new(2026,11,27),new(2026,12,1))).PurchaseReturnValuationVariance.Piastres.ShouldBe(0);
    }

}
