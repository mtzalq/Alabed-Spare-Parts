using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Alabed.Application;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// E: ScopedSalesInvoiceGateway.BuildPostedPrintModelAsync on a real SQLite file: the preview of an old
/// invoice comes from its stored snapshots and matches the posted totals (GEN-04).
public class PostedPrintModelTests
{
    private static async Task<Guid> FirstMethodAsync(Microsoft.Extensions.Hosting.IHost host)
    {
        using var s = host.Services.CreateScope();
        return (await s.ServiceProvider.GetRequiredService<Alabed.Infrastructure.Persistence.AlabedDbContext>().PaymentMethods.FirstAsync()).Id;
    }

    [Fact] public async Task Print_model_of_a_posted_invoice_maps_snapshots_totals_and_payment_type()
    {
        var f = Path.Combine(Path.GetTempPath(), $"alabed-ppm-{Guid.NewGuid():N}.db");
        var host = AppHost.Build(f, training: false);
        try
        {
            await AppHost.InitializeDatabaseAsync(host.Services);
            var gw = new ScopedSalesInvoiceGateway(host.Services.GetRequiredService<IServiceScopeFactory>());
            Guid customer, product, pu;
            using (var s = host.Services.CreateScope())
            {
                var cat = s.ServiceProvider.GetRequiredService<CatalogService>();
                var unit = await cat.CreateUnitAsync("قطعة");
                await cat.CreateWarehouseAsync("الرئيسي");
                customer = await cat.CreatePartyAsync("C1", "أحمد سالم", PartyType.Customer);
                product = await cat.CreateProductAsync("P1", "بلية 30205", unit);
                await TestStock.SeedAsync(s.ServiceProvider.GetRequiredService<Alabed.Infrastructure.Persistence.AlabedDbContext>(), product);
                pu = (await s.ServiceProvider.GetRequiredService<Alabed.Application.Abstractions.ICatalogRepository>().GetProductWithUnitsAsync(product))!.Units.First().Id;
            }

            (await gw.BuildPostedPrintModelAsync(Guid.NewGuid())).ShouldBeNull();   // unknown invoice
            var id = await gw.SaveDraftAsync(new CreateSalesInvoiceInput(new DateOnly(2026, 11, 30), customer, null, null, null, null,
                [new InvoiceLineInput(product, pu, 2m, 100m)]));
            (await gw.BuildPostedPrintModelAsync(id)).ShouldBeNull();               // drafts are not printable from the brief
            var posted = await gw.PostAsync(id, new PostSalesOptions(ReceivedAmount: 150m, AllowCreditRemainder: true, PaymentMethodId: (await FirstMethodAsync(host))));

            var m = await gw.BuildPostedPrintModelAsync(id);
            m.ShouldNotBeNull();
            m.Number.ShouldBe(posted.Number);
            m.Title.ShouldBe("فاتورة بيع");
            m.Customer.ShouldBe("أحمد سالم");
            m.PaymentType.ShouldBe("آجل جزئي");
            m.Date.ShouldBe("30/11/2026");
            var line = m.Lines.Single();
            line.Name.ShouldBe("بلية 30205"); line.Unit.ShouldBe("قطعة");
            line.Quantity.ShouldBe("2"); line.Price.ShouldContain("100");
            m.Net.ShouldContain("200"); m.Paid.ShouldContain("150"); m.Remaining.ShouldContain("50");
            m.AmountInWords.ShouldNotBeNullOrWhiteSpace();
            m.FileStamp.ShouldNotBeNull();

            // persisted received/change (cash overpayment) and absent credit fields: historical preview matches the live print
            Guid method;
            using (var s = host.Services.CreateScope())
                method = (await s.ServiceProvider.GetRequiredService<Alabed.Infrastructure.Persistence.AlabedDbContext>().PaymentMethods.FirstAsync()).Id;
            var overpaid = await gw.SaveDraftAsync(new CreateSalesInvoiceInput(new DateOnly(2026, 11, 30), null, null, null, null, null,
                [new InvoiceLineInput(product, pu, 1m, 25m)]));
            await gw.PostAsync(overpaid, new PostSalesOptions(FullCashPayment: true, PaymentMethodId: method, ReceivedAmount: 30m));
            var o = (await gw.BuildPostedPrintModelAsync(overpaid))!;
            o.Paid.ShouldBe("25.00"); o.Received.ShouldBe("30.00"); o.Change.ShouldBe("5.00"); o.PaymentType.ShouldBe("نقدي");
            var m2 = (await gw.BuildPostedPrintModelAsync(id))!;   // the credit invoice above: received 150, no change
            m2.Received.ShouldBe("150.00"); m2.Change.ShouldBeNull();
        }
        finally
        {
            host.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            foreach (var x in new[] { f, f + "-wal", f + "-shm" }) if (File.Exists(x)) File.Delete(x);
        }
    }
}
