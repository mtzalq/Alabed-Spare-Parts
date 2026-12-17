using Microsoft.Extensions.DependencyInjection;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.Transfers;
using Shouldly;
using Xunit;

/// <summary>
/// Stage 10.2 through the production gateway: the printed transfer is built from the stored document, so the paper
/// carries the batch breakdown (number, expiry, quantity per line), both warehouse names and the void reason.
/// </summary>
public class StockTransferPrintModelTests
{
    [Fact]
    public async Task The_printed_transfer_carries_the_batch_breakdown_and_the_void_reason()
    {
        var file = Path.Combine(Path.GetTempPath(), $"alabed-{Guid.NewGuid():N}.db");
        try
        {
            using var host = AppHost.Build(file);
            await AppHost.InitializeDatabaseAsync(host.Services);
            await host.Services.GetRequiredService<Alabed.Presentation.Core.Settings.IInventorySettings>().SetTrackingAsync(true);
            Guid tracked, plain, trackedUnit, plainUnit, source, dest, transferId;
            using (var s = host.Services.CreateScope())
            {
                var sp = s.ServiceProvider;
                var cat = sp.GetRequiredService<CatalogService>();
                var box = await cat.CreateUnitAsync("علبة");
                var piece = await cat.CreateUnitAsync("قطعة");
                source = await cat.CreateWarehouseAsync("المخزن الرئيسي");
                dest = await cat.CreateWarehouseAsync("فرع تاني");
                var sup = await cat.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
                tracked = await cat.CreateProductAsync("P1", "لبن", box, tracksExpiry: true);
                plain = await cat.CreateProductAsync("P2", "سكر", piece);
                trackedUnit = (await sp.GetRequiredService<ICatalogRepository>().GetProductWithUnitsAsync(tracked))!.Units.First().Id;
                plainUnit = (await sp.GetRequiredService<ICatalogRepository>().GetProductWithUnitsAsync(plain))!.Units.First().Id;
                var purchases = sp.GetRequiredService<PurchaseInvoiceService>();
                var newer = await purchases.CreateDraftAsync(new CreatePurchaseInvoiceInput(new DateOnly(2026, 12, 1), sup, null, source, null, null,
                    [new InvoiceLineInput(tracked, trackedUnit, 9m, 10m, BatchNo: "B-NEW", ExpiryDate: new DateOnly(2027, 6, 30))]));
                await purchases.PostAsync(newer);
                var older = await purchases.CreateDraftAsync(new CreatePurchaseInvoiceInput(new DateOnly(2026, 12, 2), sup, null, source, null, null,
                    [new InvoiceLineInput(tracked, trackedUnit, 5m, 10m, BatchNo: "B-OLD", ExpiryDate: new DateOnly(2026, 12, 31))]));
                await purchases.PostAsync(older);
                var plainBuy = await purchases.CreateDraftAsync(new CreatePurchaseInvoiceInput(new DateOnly(2026, 12, 2), sup, null, source, null, null,
                    [new InvoiceLineInput(plain, plainUnit, 4m, 10m)]));
                await purchases.PostAsync(plainBuy);
            }

            var gw = new ScopedStockTransferGateway(host.Services.GetRequiredService<IServiceScopeFactory>());
            var batches = await gw.BatchesAsync(tracked, source);
            batches.Select(b => b.BatchNo).ShouldBe(["B-OLD", "B-NEW"]);
            batches[0].BalanceUnits.ShouldBe(5m);
            batches[1].BalanceUnits.ShouldBe(9m);
            var oldBatch = batches.Single(b => b.BatchNo == "B-OLD");
            await gw.TransferAsync(new DateOnly(2026, 12, 10), source, dest,
                [(tracked, 2m, (Guid?)oldBatch.Id), (plain, 4m, (Guid?)null)], "نقل بضاعة");
            var posted = await gw.ListAsync();
            transferId = posted.Single().Id;

            var model = (await gw.TransferPrintModelAsync(transferId))!;
            model.Number.ShouldBe("1");
            model.DateText.ShouldBe("10/12/2026");
            model.FromWarehouse.ShouldBe("المخزن الرئيسي");
            model.ToWarehouse.ShouldBe("فرع تاني");
            model.IsVoided.ShouldBeFalse();
            model.Notes.ShouldBe("نقل بضاعة");
            model.ItemCount.ShouldBe(2);
            model.Lines.Count.ShouldBe(2);
            model.Lines[0].Product.ShouldBe("لبن");
            model.Lines[0].BatchNo.ShouldBe("B-OLD");
            model.Lines[0].ExpiryText.ShouldBe("31/12/2026");
            model.Lines[0].Quantity.ShouldBe(2m);
            model.Lines[0].Unit.ShouldBe("علبة");
            model.Lines[1].Product.ShouldBe("سكر");
            model.Lines[1].BatchNo.ShouldBe("بلا تشغيلة");
            model.Lines[1].ExpiryText.ShouldBe("-");
            model.Lines[1].Quantity.ShouldBe(4m);
            model.Lines[1].Unit.ShouldBe("قطعة");

            await gw.VoidTransferAsync(transferId, "اتحوّل بالغلط");
            var voided = (await gw.TransferPrintModelAsync(transferId))!;
            voided.IsVoided.ShouldBeTrue();
            voided.VoidReason.ShouldBe("اتحوّل بالغلط");
            voided.Lines.Count.ShouldBe(2);   // a voided transfer still prints its lines, under the red banner

            (await gw.TransferPrintModelAsync(Guid.NewGuid())).ShouldBeNull();
        }
        finally { try { File.Delete(file); } catch { } }
    }
}
