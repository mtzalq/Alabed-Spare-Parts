using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Alabed.Application;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// Real ScopedSalesInvoiceGateway.BuildPostedPrintModelAsync on a real SQLite file through AppHost (stored invoice -> print preview model).
public class PostedPrintModelIntegrationTests
{
    [Fact] public async Task Stored_posted_invoices_map_to_the_print_model_and_drafts_or_unknown_ids_give_null()
    {
        var f = Path.Combine(Path.GetTempPath(), $"alabed-pm-{Guid.NewGuid():N}.db");
        var host = AppHost.Build(f, training: false);
        try
        {
            await AppHost.InitializeDatabaseAsync(host.Services);
            Guid cust, product, pu, wh, cashMethod;
            var gw = new ScopedSalesInvoiceGateway(host.Services.GetRequiredService<IServiceScopeFactory>());
            using (var s = host.Services.CreateScope())
            {
                var cat = s.ServiceProvider.GetRequiredService<CatalogService>();
                var unit = await cat.CreateUnitAsync("قطعة");
                wh = await cat.CreateWarehouseAsync("الرئيسي");
                cashMethod = (await s.ServiceProvider.GetRequiredService<Alabed.Infrastructure.Persistence.AlabedDbContext>().PaymentMethods.FirstAsync()).Id;
                cust = await cat.CreatePartyAsync("C1", "عميل اختبار", PartyType.Customer);
                product = await cat.CreateProductAsync("P1", "بلية 30205", unit);
                await TestStock.SeedAsync(s.ServiceProvider.GetRequiredService<Alabed.Infrastructure.Persistence.AlabedDbContext>(), product);
                pu = (await s.ServiceProvider.GetRequiredService<Alabed.Application.Abstractions.ICatalogRepository>().GetProductWithUnitsAsync(product))!.Units.First().Id;
            }

            // 1) credit customer, 2 x 50.00 with a 10% line discount, picked time 14:30
            var credit = await gw.SaveDraftAsync(new CreateSalesInvoiceInput(new DateOnly(2026, 11, 27), cust, null, wh, null, null,
                [new InvoiceLineInput(product, pu, 2m, 50m, DiscountKind.Percentage, 10m)], Time: new TimeOnly(14, 30)));
            await gw.PostAsync(credit, new PostSalesOptions());
            var m = (await gw.BuildPostedPrintModelAsync(credit))!;
            m.ShouldNotBeNull();
            m.Number.ShouldNotBeNullOrEmpty();
            m.Customer.ShouldBe("عميل اختبار");
            m.Date.ShouldBe("27/11/2026");
            m.PaymentType.ShouldBe("آجل");
            m.Lines.Count.ShouldBe(1);
            m.Lines[0].Name.ShouldBe("بلية 30205");
            m.Subtotal.ShouldBe("90.00"); m.DiscountAmount.ShouldBe("0.00"); m.Net.ShouldBe("90.00");   // subtotal = sum of line totals after the line discount
            m.Lines[0].Total.ShouldBe("90.00"); m.Lines[0].Discount.ShouldNotBe("-");
            m.Paid.ShouldBe("0.00"); m.Remaining.ShouldBe("90.00");
            m.ShowDiscountColumn.ShouldBeTrue();
            m.FileStamp.ShouldBe(new DateTime(2026, 11, 27, 14, 30, 0));
            m.AmountInWords.ShouldNotBeNullOrWhiteSpace();

            // 2) walk-in cash sale, fully paid, no discount, no picked time -> still a stamp on that date
            var cash = await gw.SaveDraftAsync(new CreateSalesInvoiceInput(new DateOnly(2026, 11, 28), null, null, wh, null, null,
                [new InvoiceLineInput(product, pu, 1m, 25m)]));
            await gw.PostAsync(cash, new PostSalesOptions(FullCashPayment: true, PaymentMethodId: cashMethod, ReceivedAmount: 25m));
            var c = (await gw.BuildPostedPrintModelAsync(cash))!;
            c.Customer.ShouldBe("عميل نقدي");
            c.PaymentType.ShouldBe("نقدي");
            c.Net.ShouldBe("25.00"); c.Remaining.ShouldBe("0.00");
            c.ShowDiscountColumn.ShouldBeFalse();
            c.FileStamp!.Value.Date.ShouldBe(new DateTime(2026, 11, 28));

            // 3) a draft and an unknown id are not previewable
            var draft = await gw.SaveDraftAsync(new CreateSalesInvoiceInput(new DateOnly(2026, 11, 29), cust, null, wh, null, null,
                [new InvoiceLineInput(product, pu, 1m, 5m)]));
            (await gw.BuildPostedPrintModelAsync(draft)).ShouldBeNull();
            (await gw.BuildPostedPrintModelAsync(Guid.NewGuid())).ShouldBeNull();

            // 4) the stored snapshot does not change when the product is renamed later (GEN-04)
            using (var s = host.Services.CreateScope())
            {
                var db = s.ServiceProvider.GetRequiredService<Alabed.Infrastructure.Persistence.AlabedDbContext>();
                var p = await db.Products.FindAsync(product);
                p!.GetType().GetProperty("Name")!.SetValue(p, "اسم جديد");
                await db.SaveChangesAsync();
            }
            (await gw.BuildPostedPrintModelAsync(credit))!.Lines[0].Name.ShouldBe("بلية 30205");
        }
        finally
        {
            host.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            foreach (var x in new[] { f, f + "-wal", f + "-shm" }) if (File.Exists(x)) File.Delete(x);
        }
    }
}
