using Microsoft.Extensions.DependencyInjection;
using Rewaq.Application;
using Rewaq.Application.Abstractions;
using Rewaq.Application.Services;
using Rewaq.Composition;
using Rewaq.Domain.Common;
using Rewaq.Presentation.Core.History;
using Rewaq.Printing;
using Shouldly;
using Xunit;

namespace Rewaq.Infrastructure.Tests;

/// <summary>Faithful print content: purchase says المورد (not العميل), stored line discounts show, canceled sales keep an explicit title and the recorded reason.</summary>
public class PrintFaithfulnessTests
{
    [Fact]
    public async Task Purchase_label_line_discount_and_canceled_sales_title_are_faithful()
    {
        var f = Path.Combine(Path.GetTempPath(), $"rewaq-pf-{Guid.NewGuid():N}.db");
        var h = AppHost.Build(f, training: false);
        try
        {
            await AppHost.InitializeDatabaseAsync(h.Services);
            Guid pid, sid;
            using (var s = h.Services.CreateScope())
            {
                var sp = s.ServiceProvider;
                await sp.GetRequiredService<SettingsService>().SetTrackInventoryAsync(true);
                var cat = sp.GetRequiredService<CatalogService>();
                var unit = await cat.CreateUnitAsync("قطعة");
                var wh = await cat.CreateWarehouseAsync("الرئيسي");
                var sup = await cat.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
                var cus = await cat.CreatePartyAsync("C1", "عميل", PartyType.Customer);
                var prod = await cat.CreateProductAsync("P1", "بلية", unit);
                var pu = (await sp.GetRequiredService<ICatalogRepository>().GetProductWithUnitsAsync(prod))!.Units.First().Id;
                var pur = sp.GetRequiredService<PurchaseInvoiceService>();
                pid = await pur.CreateDraftAsync(new CreatePurchaseInvoiceInput(new DateOnly(2026, 11, 30), sup, null, wh, null, null,
                    [new InvoiceLineInput(prod, pu, 10m, 5m, DiscountKind.Percentage, 10m)]));
                await pur.PostAsync(pid);
                var sal = sp.GetRequiredService<SalesInvoiceService>();
                sid = await sal.CreateDraftAsync(new CreateSalesInvoiceInput(new DateOnly(2026, 11, 30), cus, null, wh, null, null,
                    [new InvoiceLineInput(prod, pu, 2m, 10m)]));
                await sal.PostAsync(sid, new PostSalesOptions());
            }
            var gw = new ScopedInvoiceHistoryGateway(h.Services.GetRequiredService<IServiceScopeFactory>(),
                h.Services.GetRequiredService<Rewaq.Presentation.Core.Sales.ISalesInvoiceGateway>(),
                h.Services.GetRequiredService<Rewaq.Presentation.Core.Purchases.IPurchaseInvoiceGateway>());

            var pm = (await gw.BuildPostedPrintModelAsync(InvoiceHistoryKind.Purchases, pid))!;
            pm.PartyLabel.ShouldBe("المورد");
            pm.Lines.Single().Discount.ShouldBe("10%");   // the stored percentage, not a dash
            pm.ShowDiscountColumn.ShouldBeTrue();

            var live = (await gw.BuildPostedPrintModelAsync(InvoiceHistoryKind.Sales, sid))!;
            live.PartyLabel.ShouldBe("العميل"); live.Title.ShouldBe("فاتورة بيع"); live.FooterNote.ShouldBeNull();   // sales default unchanged

            using (var s = h.Services.CreateScope())
                await s.ServiceProvider.GetRequiredService<SalesInvoiceService>().VoidAsync(sid, "فاتورة غلط");
            var canceled = (await gw.BuildPostedPrintModelAsync(InvoiceHistoryKind.Sales, sid))!;
            canceled.Title.ShouldBe("فاتورة بيع ملغية");
            canceled.FooterNote!.ShouldContain("فاتورة غلط");
            canceled.FooterNote.Split("فاتورة ملغية").Length.ShouldBe(2);
        }
        finally
        {
            h.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            foreach (var x in new[] { f, f + "-wal", f + "-shm" }) if (File.Exists(x)) File.Delete(x);
        }
    }
}
