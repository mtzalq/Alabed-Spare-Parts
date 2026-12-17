using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Alabed.Application;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.History;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>Real IInvoiceHistoryGateway through AppHost on a real SQLite file: the history screen's
/// "اعرض الفاتورة" builds the stored-snapshot print model through the same gateways the invoice screens use.</summary>
public class HistoryPreviewIntegrationTests
{
    [Fact]
    public async Task History_gateway_builds_the_preview_of_a_posted_invoice_and_refuses_drafts_and_unknown_ids()
    {
        var f = Path.Combine(Path.GetTempPath(), $"alabed-histpm-{Guid.NewGuid():N}.db");
        var host = AppHost.Build(f, training: false);
        try
        {
            await AppHost.InitializeDatabaseAsync(host.Services);
            Guid product, pu, wh;
            var sales = new ScopedSalesInvoiceGateway(host.Services.GetRequiredService<IServiceScopeFactory>());
            using (var s = host.Services.CreateScope())
            {
                var cat = s.ServiceProvider.GetRequiredService<CatalogService>();
                var unit = await cat.CreateUnitAsync("قطعة");
                wh = await cat.CreateWarehouseAsync("الرئيسي");
                var cust = await cat.CreatePartyAsync("C1", "عميل اختبار", PartyType.Customer);
                product = await cat.CreateProductAsync("P1", "بلية 30205", unit);
                await TestStock.SeedAsync(s.ServiceProvider.GetRequiredService<Persistence.AlabedDbContext>(), product);
                pu = (await s.ServiceProvider.GetRequiredService<Alabed.Application.Abstractions.ICatalogRepository>().GetProductWithUnitsAsync(product))!.Units.First().Id;
            }

            var history = host.Services.GetRequiredService<IInvoiceHistoryGateway>();
            history.ShouldBeOfType<ScopedInvoiceHistoryGateway>();

            var postedId = await sales.SaveDraftAsync(new CreateSalesInvoiceInput(new DateOnly(2026, 11, 27), null, null, wh, null, null,
                [new InvoiceLineInput(product, pu, 1m, 25m)]));
            await sales.PostAsync(postedId, new PostSalesOptions());

            var model = await history.BuildPostedPrintModelAsync(InvoiceHistoryKind.Sales, postedId);
            model.ShouldNotBeNull();
            model!.Number.ShouldNotBeNullOrEmpty();
            model.Net.ShouldBe("25.00");

            // a draft and an unknown id are not previewable through the history screen either
            var draftId = await sales.SaveDraftAsync(new CreateSalesInvoiceInput(new DateOnly(2026, 11, 29), null, null, wh, null, null,
                [new InvoiceLineInput(product, pu, 1m, 5m)]));
            (await history.BuildPostedPrintModelAsync(InvoiceHistoryKind.Sales, draftId)).ShouldBeNull();
            (await history.BuildPostedPrintModelAsync(InvoiceHistoryKind.Sales, Guid.NewGuid())).ShouldBeNull();
            (await history.BuildPostedPrintModelAsync(InvoiceHistoryKind.Purchases, Guid.NewGuid())).ShouldBeNull();
        }
        finally
        {
            host.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            foreach (var x in new[] { f, f + "-wal", f + "-shm" }) if (File.Exists(x)) File.Delete(x);
        }
    }
}
