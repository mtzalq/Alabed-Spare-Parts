using Microsoft.Extensions.DependencyInjection;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Stock;
using Alabed.Presentation.Core.Purchases;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>
/// wip32 delta gate: purchase void through the PRODUCTION gateway on a real SQLite file.
/// Mandatory reason, refusal after consumed stock, no partial status/stock/payment effects,
/// success unwinds stock at original cost and preserves the original document.
/// </summary>
public class PurchaseVoidGatewayExtraTests
{
    private static async Task<(Microsoft.Extensions.Hosting.IHost H, string F)> Start()
    {
        var f = Path.Combine(Path.GetTempPath(), $"alabed-pvoid-{Guid.NewGuid():N}.db");
        var h = AppHost.Build(f, training: false);
        await AppHost.InitializeDatabaseAsync(h.Services);
        return (h, f);
    }

    private static void Cleanup(Microsoft.Extensions.Hosting.IHost h, string f)
    { h.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); foreach (var x in new[] { f, f + "-wal", f + "-shm" }) if (File.Exists(x)) File.Delete(x); }

    private sealed class Ctx
    {
        public Guid Product, ProductUnit, Warehouse, Supplier, Customer;
    }

    private static async Task<Ctx> Seed(Microsoft.Extensions.Hosting.IHost h)
    {
        var c = new Ctx();
        using var s = h.Services.CreateScope();
        var sp = s.ServiceProvider;
        await sp.GetRequiredService<SettingsService>().SetTrackInventoryAsync(true);
        var cat = sp.GetRequiredService<CatalogService>();
        var unit = await cat.CreateUnitAsync("قطعة");
        c.Warehouse = await cat.CreateWarehouseAsync("الرئيسي");
        c.Supplier = await cat.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        c.Customer = await cat.CreatePartyAsync("C1", "عميل", PartyType.Customer);
        c.Product = await cat.CreateProductAsync("P1", "بلية", unit);
        c.ProductUnit = (await sp.GetRequiredService<ICatalogRepository>().GetProductWithUnitsAsync(c.Product))!.Units.First().Id;
        return c;
    }

    private static async Task<Guid> PostPurchase(Microsoft.Extensions.Hosting.IHost h, Ctx c, decimal qty, decimal price)
    {
        using var s = h.Services.CreateScope();
        var purchases = s.ServiceProvider.GetRequiredService<PurchaseInvoiceService>();
        var id = await purchases.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            new DateOnly(2026, 11, 30), c.Supplier, null, c.Warehouse, null, null,
            [new InvoiceLineInput(c.Product, c.ProductUnit, qty, price)]));
        await purchases.PostAsync(id);
        return id;
    }

    private static async Task<(DocumentStatus Status, string? Number, int Lines, int Movements, decimal OnHand, long Value)> Read(
        Microsoft.Extensions.Hosting.IHost h, Ctx c, Guid invoiceId)
    {
        using var s = h.Services.CreateScope();
        var sp = s.ServiceProvider;
        var inv = await sp.GetRequiredService<IPurchaseInvoiceRepository>().GetWithLinesAsync(invoiceId);
        var movements = await sp.GetRequiredService<IStockRepository>().ListAllMovementsAsync();
        var pos = await sp.GetRequiredService<InventoryService>().GetPositionAsync(c.Product, c.Warehouse);
        return (inv!.Status, inv.Number, inv.Lines.Count, movements.Count, pos.QuantityOnHand.ToUnits(), pos.StockValue.Piastres);
    }

    [Fact]
    public async Task Void_through_the_gateway_unwinds_stock_at_original_cost_and_preserves_the_document()
    {
        var (h, f) = await Start();
        try
        {
            var c = await Seed(h);
            var pid = await PostPurchase(h, c, 10m, 5m);
            var afterBuy = await Read(h, c, pid);
            afterBuy.OnHand.ShouldBe(10m);
            afterBuy.Value.ShouldBe(5000);

            var gateway = h.Services.GetRequiredService<IPurchaseInvoiceGateway>();
            await gateway.VoidAsync(pid, "فاتورة غلط");

            var after = await Read(h, c, pid);
            after.Status.ShouldBe(DocumentStatus.Voided);
            after.Number.ShouldBe(afterBuy.Number, "the original document keeps its number and stays visible");
            after.Lines.ShouldBe(1);
            after.OnHand.ShouldBe(0m);
            after.Value.ShouldBe(0, "the reversal removes value at the original cost, nothing left behind");
            after.Movements.ShouldBe(afterBuy.Movements + 1, "exactly one reversal movement was appended, nothing rewritten");

            // Cancellation/no-op: a second void refuses and changes nothing.
            var ex = await Should.ThrowAsync<DomainException>(() => gateway.VoidAsync(pid, "مرة تانية"));
            (await Read(h, c, pid)).Movements.ShouldBe(after.Movements);
        }
        finally { Cleanup(h, f); }
    }

    [Fact]
    public async Task Void_without_a_reason_is_refused_before_anything_changes()
    {
        var (h, f) = await Start();
        try
        {
            var c = await Seed(h);
            var pid = await PostPurchase(h, c, 4m, 5m);
            var before = await Read(h, c, pid);
            var gateway = h.Services.GetRequiredService<IPurchaseInvoiceGateway>();
            await Should.ThrowAsync<DomainException>(() => gateway.VoidAsync(pid, "   "));
            var after = await Read(h, c, pid);
            after.ShouldBe(before, "no partial effects: status, movements, stock and value untouched");
        }
        finally { Cleanup(h, f); }
    }

    [Fact]
    public async Task Void_after_the_goods_were_sold_is_refused_with_no_partial_effects()
    {
        var (h, f) = await Start();
        try
        {
            var c = await Seed(h);
            var pid = await PostPurchase(h, c, 5m, 5m);
            using (var s = h.Services.CreateScope())
            {
                var sales = s.ServiceProvider.GetRequiredService<SalesInvoiceService>();
                var sid = await sales.CreateDraftAsync(new CreateSalesInvoiceInput(
                    new DateOnly(2026, 11, 30), c.Customer, null, c.Warehouse, null, null,
                    [new InvoiceLineInput(c.Product, c.ProductUnit, 5m, 12m)]));
                await sales.PostAsync(sid, new PostSalesOptions());
            }
            var before = await Read(h, c, pid);
            var gateway = h.Services.GetRequiredService<IPurchaseInvoiceGateway>();
            await Should.ThrowAsync<DomainException>(() => gateway.VoidAsync(pid, "بعد البيع"));
            var after = await Read(h, c, pid);
            after.ShouldBe(before, "the invoice stays posted, stock and movements untouched");
            after.Status.ShouldBe(DocumentStatus.Posted);
        }
        finally { Cleanup(h, f); }
    }
}
