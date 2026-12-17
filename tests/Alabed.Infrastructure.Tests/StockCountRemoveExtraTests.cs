using Microsoft.Extensions.DependencyInjection;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.StockCount;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>
/// wip31 delta gate: stocktake line delete wired through the real gateway on a real SQLite file.
/// Row really removed (not reset to book), unrelated counts retained, draft-only restriction,
/// persisted reload correct, no stock side effects.
/// </summary>
public class StockCountRemoveExtraTests
{
    private static async Task<(Microsoft.Extensions.Hosting.IHost H, string F)> Start()
    {
        var f = Path.Combine(Path.GetTempPath(), $"alabed-count-{Guid.NewGuid():N}.db");
        var h = AppHost.Build(f, training: false);
        await AppHost.InitializeDatabaseAsync(h.Services);
        return (h, f);
    }

    private static void Cleanup(Microsoft.Extensions.Hosting.IHost h, string f)
    { h.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); foreach (var x in new[] { f, f + "-wal", f + "-shm" }) if (File.Exists(x)) File.Delete(x); }

    [Fact]
    public async Task Remove_count_through_the_gateway_deletes_only_that_line_and_stays_deleted_after_reload()
    {
        var (h, f) = await Start();
        try
        {
            Guid productA, productB;
            using (var s = h.Services.CreateScope())
            {
                var sp = s.ServiceProvider;
                await sp.GetRequiredService<SettingsService>().SetTrackInventoryAsync(true);
                var cat = sp.GetRequiredService<CatalogService>();
                var unit = await cat.CreateUnitAsync("قطعة");
                productA = await cat.CreateProductAsync("PA", "بلية أ", unit);
                productB = await cat.CreateProductAsync("PB", "بلية ب", unit);
                var supplier = await cat.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
                var wh = await cat.CreateWarehouseAsync("الرئيسي");
                var purchases = sp.GetRequiredService<PurchaseInvoiceService>();
                var pa = await purchases.CreateDraftAsync(new CreatePurchaseInvoiceInput(
                    new DateOnly(2026, 11, 30), supplier, null, wh, null, null,
                    [new InvoiceLineInput(productA, (await sp.GetRequiredService<ICatalogRepository>().GetProductWithUnitsAsync(productA))!.Units.First().Id, 10m, 5m),
                     new InvoiceLineInput(productB, (await sp.GetRequiredService<ICatalogRepository>().GetProductWithUnitsAsync(productB))!.Units.First().Id, 20m, 5m)]));
                await purchases.PostAsync(pa);
            }

            var gateway = h.Services.GetRequiredService<IStockCountGateway>();
            var (sessionId, _) = await gateway.CreateSessionAsync(new DateOnly(2026, 11, 30));
            await gateway.SetCountAsync(sessionId, productA, Quantity.FromUnits(9m));
            await gateway.SetCountAsync(sessionId, productB, Quantity.FromUnits(21m));

            int movesBefore;
            using (var s = h.Services.CreateScope())
                movesBefore = (await s.ServiceProvider.GetRequiredService<IStockRepository>().ListAllMovementsAsync()).Count;

            await gateway.RemoveCountAsync(sessionId, productA);

            // Row really gone, not reset to book; B retained with its own count; nothing touched stock.
            using (var s = h.Services.CreateScope())
            {
                var session = await s.ServiceProvider.GetRequiredService<IStockCountRepository>().GetWithLinesAsync(sessionId);
                session!.Lines.ShouldHaveSingleItem();
                session.Lines.Single().ProductId.ShouldBe(productB);
                session.Lines.Single().CountedQuantity.ToUnits().ShouldBe(21m);
                (await s.ServiceProvider.GetRequiredService<IStockRepository>().ListAllMovementsAsync()).Count.ShouldBe(movesBefore);
            }

            // Removing it again refuses: there is no reset-to-book substitute hiding behind delete.
            await Should.ThrowAsync<DomainException>(() => gateway.RemoveCountAsync(sessionId, productA));

            // Persisted reload in a fresh scope still shows exactly one line.
            using (var s = h.Services.CreateScope())
            {
                var reloaded = await s.ServiceProvider.GetRequiredService<IStockCountRepository>().GetWithLinesAsync(sessionId);
                reloaded!.Lines.ShouldHaveSingleItem();
                reloaded.Lines.Single().ProductId.ShouldBe(productB);
            }

            // Draft-only: once approved, delete refuses.
            await gateway.ApproveAsync(sessionId);
            var ex = await Should.ThrowAsync<DomainException>(() => gateway.RemoveCountAsync(sessionId, productB));
            ex.Message.ShouldContain("معتمدة");
        }
        finally { Cleanup(h, f); }
    }
}
