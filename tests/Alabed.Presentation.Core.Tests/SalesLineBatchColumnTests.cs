using Microsoft.Extensions.DependencyInjection;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.Sales;
using Shouldly;
using Xunit;

/// <summary>
/// Stage 10.3 through the production gateway: a line for an expiry-tracked item arrives with the oldest batch that
/// still has stock already picked and its balance beside it, and the sale sends that batch. An item that does not
/// track expiry gets no batch at all.
/// </summary>
public class SalesLineBatchColumnTests
{
    [Fact]
    public async Task A_tracked_line_is_pre_picked_from_the_oldest_batch_and_sends_its_id()
    {
        var file = Path.Combine(Path.GetTempPath(), $"alabed-{Guid.NewGuid():N}.db");
        try
        {
            using var host = AppHost.Build(file);
            await AppHost.InitializeDatabaseAsync(host.Services);
            await host.Services.GetRequiredService<Alabed.Presentation.Core.Settings.IInventorySettings>().SetTrackingAsync(true);
            Guid tracked, plain, trackedUnit, plainUnit, source;
            using (var s = host.Services.CreateScope())
            {
                var sp = s.ServiceProvider;
                var cat = sp.GetRequiredService<CatalogService>();
                var box = await cat.CreateUnitAsync("علبة");
                var piece = await cat.CreateUnitAsync("قطعة");
                source = await cat.CreateWarehouseAsync("المخزن الرئيسي");
                var sup = await cat.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
                tracked = await cat.CreateProductAsync("P1", "لبن", box, tracksExpiry: true);
                plain = await cat.CreateProductAsync("P2", "سكر", piece);
                trackedUnit = (await sp.GetRequiredService<ICatalogRepository>().GetProductWithUnitsAsync(tracked))!.Units.First().Id;
                plainUnit = (await sp.GetRequiredService<ICatalogRepository>().GetProductWithUnitsAsync(plain))!.Units.First().Id;
                var purchases = sp.GetRequiredService<PurchaseInvoiceService>();
                var later = await purchases.CreateDraftAsync(new CreatePurchaseInvoiceInput(new DateOnly(2026, 12, 1), sup, null, source, null, null,
                    [new InvoiceLineInput(tracked, trackedUnit, 6m, 10m, BatchNo: "B-LATE", ExpiryDate: new DateOnly(2027, 6, 30))]));
                await purchases.PostAsync(later);
                var sooner = await purchases.CreateDraftAsync(new CreatePurchaseInvoiceInput(new DateOnly(2026, 12, 2), sup, null, source, null, null,
                    [new InvoiceLineInput(tracked, trackedUnit, 4m, 10m, BatchNo: "B-SOON", ExpiryDate: new DateOnly(2026, 12, 31))]));
                await purchases.PostAsync(sooner);
                var plainBuy = await purchases.CreateDraftAsync(new CreatePurchaseInvoiceInput(new DateOnly(2026, 12, 2), sup, null, source, null, null,
                    [new InvoiceLineInput(plain, plainUnit, 7m, 5m)]));
                await purchases.PostAsync(plainBuy);
            }

            var vm = host.Services.GetRequiredService<SalesInvoiceViewModel>();
            await vm.Warehouse.LoadAsync();
            vm.Warehouse.Selected = vm.Warehouse.Options.First(o => o.Id == source);   // the stock lives in this one
            var search = host.Services.GetRequiredService<IProductSearch>();

            var trackedHit = (await search.SearchAsync("لبن", 5)).First(h => h.ProductId == tracked);
            await vm.BeginAddAsync(trackedHit);
            await vm.CommitPendingAddCommand.ExecuteAsync(null);
            var line = vm.Lines.Single();
            line.TracksExpiry.ShouldBeTrue();
            line.SelectedBatch.ShouldNotBeNull();
            line.SelectedBatch!.BatchNo.ShouldBe("B-SOON");        // oldest expiry with stock, picked for the cashier
            line.AvailableText.ShouldBe("4");
            vm.BuildInput().Lines.Single().BatchId.ShouldBe(line.SelectedBatch.Id);

            var plainHit = (await search.SearchAsync("سكر", 5)).First(h => h.ProductId == plain);
            await vm.BeginAddAsync(plainHit);
            await vm.CommitPendingAddCommand.ExecuteAsync(null);
            var plainLine = vm.Lines.Last();
            plainLine.TracksExpiry.ShouldBeFalse();
            plainLine.Batches.ShouldBeEmpty();
            plainLine.SelectedBatch.ShouldBeNull();
            plainLine.AvailableText.ShouldBe("");
            vm.BuildInput().Lines.Last().BatchId.ShouldBeNull();
        }
        finally { try { File.Delete(file); } catch { } }
    }
}
