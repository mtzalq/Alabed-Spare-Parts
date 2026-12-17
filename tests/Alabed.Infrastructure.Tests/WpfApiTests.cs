using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

public class WpfApiTests
{
    [Fact]
    public async Task Party_search_balances_sell_check_and_customer_brief()
    {
        var conn = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        conn.Open();
        await using var _ = conn;
        var ctx = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(conn).Options);
        ctx.Database.EnsureCreated();
        var clock = new FixedClock(new DateTime(2026, 11, 30, 10, 0, 0, DateTimeKind.Utc));
        ICatalogRepository catalog = new CatalogRepository(ctx);
        ISalesInvoiceRepository sales = new SalesInvoiceRepository(ctx);
        IPurchaseInvoiceRepository purchase = new PurchaseInvoiceRepository(ctx);
        IStockRepository stock = new StockRepository(ctx);
        IDocumentSequenceRepository seq = new DocumentSequenceRepository(ctx);
        IPartyPaymentRepository payments = new PartyPaymentRepository(ctx);
        ISettingsRepository settings = new SettingsRepository(ctx);
        IUnitOfWork uow = new UnitOfWork(ctx);
        var cat = new CatalogService(catalog, uow);
        var sal = new SalesInvoiceService(sales, purchase, catalog, stock, seq, payments, settings, uow, clock);
        var pur = new PurchaseInvoiceService(purchase, catalog, stock, seq, settings, uow, clock);
        var inv = new InventoryService(stock, settings);
        await new SettingsService(settings, uow).SetTrackInventoryAsync(true);

        var unit = await cat.CreateUnitAsync("قطعة");
        var wh = await cat.CreateWarehouseAsync("المخزن الرئيسي");
        var s1 = await cat.CreatePartyAsync("S-1", "مورد النور", PartyType.Supplier);
        await cat.CreatePartyAsync("S-2", "شركة الأمل", PartyType.Supplier);
        await cat.CreatePartyAsync("S-3", "نور للتجارة", PartyType.Both);
        var cust = await cat.CreatePartyAsync("C-1", "عميل أحمد", PartyType.Customer);
        var p = await cat.CreateProductAsync("P-1", "بلية", unit);
        var p2 = await cat.CreateProductAsync("P-2", "فرامل", unit);
        var pu = (await new CatalogRepository(ctx).GetProductWithUnitsAsync(p))!.Units.First().Id;

        // supplier search: contains, starts-with first, customers excluded
        var r = await cat.SearchPartiesAsync("نور", suppliers: true);
        r.Select(x => x.Name).ShouldBe(["نور للتجارة", "مورد النور"]);
        (await cat.SearchPartiesAsync("أحمد", suppliers: true)).ShouldBeEmpty();
        (await cat.SearchPartiesAsync("أحمد", suppliers: false)).Count.ShouldBe(1);
        (await cat.SearchPartiesAsync("", suppliers: true)).Count.ShouldBe(3);

        // balances and sell check
        var d = await pur.CreateDraftAsync(new CreatePurchaseInvoiceInput(new DateOnly(2026, 11, 30), s1, "X1", wh, null, null,
            [new InvoiceLineInput(p, pu, 10m, 5m)]));
        await pur.PostAsync(d);
        var b = await inv.GetBalancesAsync([p, p2], wh);
        b.Single(x => x.ProductId == p).OnHand.ShouldBe(10m);
        b.Single(x => x.ProductId == p2).OnHand.ShouldBe(0m);
        (await inv.CheckCanSellAsync(p, wh, 4m)).Ok.ShouldBeTrue();
        (await inv.CheckCanSellAsync(p, wh, 11m)).Message.ShouldBe("الرصيد المتاح 10 بس، مينفعش تبيع أكتر من كده.");
        var zero = await inv.CheckCanSellAsync(p2, wh);
        zero.Ok.ShouldBeFalse();
        zero.Message.ShouldBe("الصنف ده رصيده صفر، مينفعش يتباع.");

        // customer brief: only posted, newest first, item count
        var sd = await sal.CreateDraftAsync(new CreateSalesInvoiceInput(new DateOnly(2026, 11, 30), cust, null, wh, null, null,
            [new InvoiceLineInput(p, pu, 2m, 10m)]));
        await sal.PostAsync(sd, new PostSalesOptions());
        await sal.CreateDraftAsync(new CreateSalesInvoiceInput(new DateOnly(2026, 11, 30), cust, null, wh, null, null,
            [new InvoiceLineInput(p, pu, 1m, 10m)]));
        var brief = await sal.GetCustomerInvoiceBriefAsync(cust);
        brief.Count.ShouldBe(1);
        brief[0].InvoiceId.ShouldBe(sd);
        brief[0].ItemCount.ShouldBe(1);
        brief[0].Total.Piastres.ShouldBe(2000);
    }
}
