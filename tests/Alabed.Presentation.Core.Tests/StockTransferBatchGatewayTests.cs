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
/// Stage 10.1 through the production gateway: the picker lists only batches that still hold a balance in the
/// source warehouse, oldest expiry first, and a transfer posted from the screen moves that batch, not the pool.
/// </summary>
public class StockTransferBatchGatewayTests
{
    [Fact]
    public async Task The_picker_lists_batches_with_a_source_balance_oldest_first_and_the_transfer_moves_that_batch()
    {
        var file = Path.Combine(Path.GetTempPath(), $"alabed-{Guid.NewGuid():N}.db");
        try
        {
            using var host = AppHost.Build(file);
            await AppHost.InitializeDatabaseAsync(host.Services);
            await host.Services.GetRequiredService<Alabed.Presentation.Core.Settings.IInventorySettings>().SetTrackingAsync(true);
            Guid prod, pu, source, dest;
            using (var s = host.Services.CreateScope())
            {
                var sp = s.ServiceProvider;
                var cat = sp.GetRequiredService<CatalogService>();
                var unit = await cat.CreateUnitAsync("علبة");
                source = await cat.CreateWarehouseAsync("المخزن الرئيسي");
                dest = await cat.CreateWarehouseAsync("فرع تاني");
                var sup = await cat.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
                prod = await cat.CreateProductAsync("P1", "لبن", unit, tracksExpiry: true);
                pu = (await sp.GetRequiredService<ICatalogRepository>().GetProductWithUnitsAsync(prod))!.Units.First().Id;
                var purchases = sp.GetRequiredService<PurchaseInvoiceService>();
                // Two batches of the same item: the later expiry is bought first, so "oldest first" is not insertion order.
                var newer = await purchases.CreateDraftAsync(new CreatePurchaseInvoiceInput(new DateOnly(2026, 12, 1), sup, null, source, null, null,
                    [new InvoiceLineInput(prod, pu, 9m, 10m, BatchNo: "B-NEW", ExpiryDate: new DateOnly(2027, 6, 30))]));
                await purchases.PostAsync(newer);
                var older = await purchases.CreateDraftAsync(new CreatePurchaseInvoiceInput(new DateOnly(2026, 12, 2), sup, null, source, null, null,
                    [new InvoiceLineInput(prod, pu, 5m, 10m, BatchNo: "B-OLD", ExpiryDate: new DateOnly(2026, 12, 31))]));
                await purchases.PostAsync(older);
            }

            var gw = new ScopedStockTransferGateway(host.Services.GetRequiredService<IServiceScopeFactory>());
            var listed = await gw.BatchesAsync(prod, source);
            listed.Select(b => b.BatchNo).ShouldBe(["B-OLD", "B-NEW"]);   // oldest expiry first, not the order they were bought
            listed[0].BalanceUnits.ShouldBe(5m);
            listed[1].BalanceUnits.ShouldBe(9m);

            var oldest = listed[0];
            await gw.TransferAsync(new DateOnly(2026, 12, 10), source, dest, [(prod, 2m, (Guid?)oldest.Id)], null);

            var after = await gw.BatchesAsync(prod, source);
            after.Single(b => b.BatchNo == "B-OLD").BalanceUnits.ShouldBe(3m);   // only this batch moved
            after.Single(b => b.BatchNo == "B-NEW").BalanceUnits.ShouldBe(9m);

            // Emptying the batch takes it off the picker instead of offering a zero balance.
            await gw.TransferAsync(new DateOnly(2026, 12, 10), source, dest, [(prod, 3m, (Guid?)oldest.Id)], null);
            (await gw.BatchesAsync(prod, source)).Select(b => b.BatchNo).ShouldBe(["B-NEW"]);

            // And an item that does not track expiry offers no batches at all (the screen shows its single blank option).
            Guid plain;
            using (var s2 = host.Services.CreateScope())
                plain = await s2.ServiceProvider.GetRequiredService<CatalogService>().CreateProductAsync("P2", "مسامير", (await s2.ServiceProvider.GetRequiredService<ICatalogRepository>().ListUnitsAsync())!.First().Id);
            (await gw.BatchesAsync(plain, source)).ShouldBeEmpty();
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); if (File.Exists(file)) File.Delete(file); }
    }

    [Fact]
    public async Task A_posted_transfer_voids_through_the_gateway_and_the_list_shows_it_voided_with_its_reason()
    {
        var file = Path.Combine(Path.GetTempPath(), $"alabed-{Guid.NewGuid():N}.db");
        try
        {
            using var host = AppHost.Build(file);
            await AppHost.InitializeDatabaseAsync(host.Services);
            await host.Services.GetRequiredService<Alabed.Presentation.Core.Settings.IInventorySettings>().SetTrackingAsync(true);
            Guid prod, source, dest;
            using (var s = host.Services.CreateScope())
            {
                var sp = s.ServiceProvider;
                var cat = sp.GetRequiredService<CatalogService>();
                var unit = await cat.CreateUnitAsync("قطعة");
                source = await cat.CreateWarehouseAsync("مخزن توزيع");
                dest = await cat.CreateWarehouseAsync("فرع تالت");
                var sup = await cat.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
                prod = await cat.CreateProductAsync("P1", "بلية", unit);
                var pu = (await sp.GetRequiredService<ICatalogRepository>().GetProductWithUnitsAsync(prod))!.Units.First().Id;
                var purchases = sp.GetRequiredService<PurchaseInvoiceService>();
                var inv = await purchases.CreateDraftAsync(new CreatePurchaseInvoiceInput(new DateOnly(2026, 12, 1), sup, null, source, null, null,
                    [new InvoiceLineInput(prod, pu, 10m, 10m)]));
                await purchases.PostAsync(inv);
            }

            var gw = new ScopedStockTransferGateway(host.Services.GetRequiredService<IServiceScopeFactory>());
            await gw.TransferAsync(new DateOnly(2026, 12, 10), source, dest, [(prod, 4m, (Guid?)null)], null);
            var posted = (await gw.ListAsync()).Single();
            posted.IsVoided.ShouldBeFalse();
            posted.StatusText.ShouldBe("مرحّل");

            await gw.VoidTransferAsync(posted.Id, "اتحوّل بالغلط");
            var after = (await gw.ListAsync()).Single();
            after.IsVoided.ShouldBeTrue();
            after.StatusText.ShouldContain("اتحوّل بالغلط");
            after.Number.ShouldBe(posted.Number);          // the number stays, the reason is shown

            // The quantity and the value came back to the source warehouse, and the destination is empty again.
            using var s2 = host.Services.CreateScope();
            var stock = s2.ServiceProvider.GetRequiredService<IStockRepository>();
            var atSource = Alabed.Domain.Services.StockLedger.Replay(await stock.GetMovementsAsync(prod, source));
            var atDest = Alabed.Domain.Services.StockLedger.Replay(await stock.GetMovementsAsync(prod, dest));
            atSource.QuantityOnHand.ToUnits().ShouldBe(10m);
            atDest.QuantityOnHand.IsZero.ShouldBeTrue();
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); if (File.Exists(file)) File.Delete(file); }
    }
}
