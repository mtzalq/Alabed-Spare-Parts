using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Alabed.Infrastructure.Persistence;
using Alabed.Presentation.Core.Purchases;
using Alabed.Presentation.Core.Sales;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>
/// v36c purchase-history gate through the production gateway on a real SQLite file:
/// supplier isolation, latest-first order, the 10-row limit, posted-only statuses, and the
/// preview financial mapping (OtherCharges in GrandTotal, persisted PaidAmount, no received/change).
/// </summary>
public class PurchaseHistoryExtraTests
{
    private static async Task<(Microsoft.Extensions.Hosting.IHost H, string F)> Start()
    {
        var f = Path.Combine(Path.GetTempPath(), $"alabed-phist-{Guid.NewGuid():N}.db");
        var h = AppHost.Build(f, training: false);
        await AppHost.InitializeDatabaseAsync(h.Services);
        return (h, f);
    }

    private static void Cleanup(Microsoft.Extensions.Hosting.IHost h, string f)
    { h.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); foreach (var x in new[] { f, f + "-wal", f + "-shm" }) if (File.Exists(x)) File.Delete(x); }

    [Fact]
    public async Task Supplier_brief_is_isolated_latest_first_limited_and_posted_only()
    {
        var (h, f) = await Start();
        try
        {
            Guid supA, supB, product, productUnit, wh;
            using (var s = h.Services.CreateScope())
            {
                var sp = s.ServiceProvider;
                var cat = sp.GetRequiredService<CatalogService>();
                var unit = await cat.CreateUnitAsync("قطعة");
                wh = await cat.CreateWarehouseAsync("الرئيسي");
                supA = await cat.CreatePartyAsync("SA", "مورد أ", PartyType.Supplier);
                supB = await cat.CreatePartyAsync("SB", "مورد ب", PartyType.Supplier);
                product = await cat.CreateProductAsync("P1", "بلية", unit);
                productUnit = (await sp.GetRequiredService<ICatalogRepository>().GetProductWithUnitsAsync(product))!.Units.First().Id;
                var purchases = sp.GetRequiredService<PurchaseInvoiceService>();
                async Task<string> Post(Guid sup, int day, decimal price, bool voidIt = false, bool keepDraft = false)
                {
                    var id = await purchases.CreateDraftAsync(new CreatePurchaseInvoiceInput(
                        new DateOnly(2026, 11, day), sup, null, wh, null, null,
                        [new InvoiceLineInput(product, productUnit, 1m, price)]));
                    if (keepDraft) return "draft";
                    await purchases.PostAsync(id);
                    var n = (await sp.GetRequiredService<IPurchaseInvoiceRepository>().GetWithLinesAsync(id))!.Number!;
                    if (voidIt) await purchases.VoidAsync(id, "غلط");
                    return n;
                }
                // 12 posted for A across three days (times differ via the clock), one draft, one voided; 2 posted for B.
                for (var i = 0; i < 12; i++) await Post(supA, 25 + i / 4, 10m + i);
                var draftNumber = await Post(supA, 28, 99m, keepDraft: true);
                var voidedNumber = await Post(supA, 28, 98m, voidIt: true);
                await Post(supB, 28, 50m);
                await Post(supB, 27, 60m);

                var gateway = sp.GetRequiredService<IPurchaseInvoiceGateway>();
                var briefA = await gateway.SupplierBriefAsync(supA);
                var briefB = await gateway.SupplierBriefAsync(supB);

                briefA.Count.ShouldBe(10, "the brief caps at 10 rows");
                briefA.ShouldAllBe(r => r.Number != draftNumber && r.Number != voidedNumber,
                    "drafts and voided invoices never appear");
                briefA.Select(r => r.Date).ShouldBe(briefA.Select(r => r.Date).OrderByDescending(d => d).ToList(),
                    "latest first");
                briefA.First().Date.ShouldBe(new DateOnly(2026, 11, 27));
                briefA.First().ItemCount.ShouldBe(1);
                briefA.First().Total.Piastres.ShouldBe(2100, "line total of the latest invoice (21.00)");
                briefA.ShouldNotContain(r => r.Total.Piastres == 5000 || r.Total.Piastres == 6000, "supplier isolation");

                briefB.Count.ShouldBe(2);
                briefB.Select(r => r.Total.Piastres).ShouldBe([5000L, 6000L]);
            }
        }
        finally { Cleanup(h, f); }
    }

    [Fact]
    public async Task Preview_maps_charges_grand_total_and_persisted_paid_with_no_received_or_change()
    {
        var (h, f) = await Start();
        try
        {
            using (var s = h.Services.CreateScope())
            {
                var sp = s.ServiceProvider;
                var cat = sp.GetRequiredService<CatalogService>();
                var unit = await cat.CreateUnitAsync("قطعة");
                var wh = await cat.CreateWarehouseAsync("الرئيسي");
                var sup = await cat.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
                var product = await cat.CreateProductAsync("P1", "بلية", unit);
                var pu = (await sp.GetRequiredService<ICatalogRepository>().GetProductWithUnitsAsync(product))!.Units.First().Id;
                var purchases = sp.GetRequiredService<PurchaseInvoiceService>();
                var pid = await purchases.CreateDraftAsync(new CreatePurchaseInvoiceInput(
                    new DateOnly(2026, 11, 27), sup, null, wh, null, null,
                    [new InvoiceLineInput(product, pu, 2m, 10m)], OtherCharges: 5m));
                await purchases.PostAsync(pid);
                // A partial payment persisted earlier (crafted: allocation flow is another slice).
                await sp.GetRequiredService<AlabedDbContext>().Database.ExecuteSqlRawAsync(
                    "UPDATE PurchaseInvoices SET PaidAmount = 400 WHERE Id = {0}", pid);

                var gateway = sp.GetRequiredService<IPurchaseInvoiceGateway>();
                var model = await gateway.BuildPostedPrintModelAsync(pid);
                model.ShouldNotBeNull();
                model.Net.ShouldBe(Fmt.Money(Money.FromPiastres(2500)), "GrandTotal = goods 20.00 + charges 5.00");
                model.Paid.ShouldBe(Fmt.Money(Money.FromPiastres(400)), "PaidAmount is the persisted truth");
                model.Remaining.ShouldBe(Fmt.Money(Money.FromPiastres(2500)));   // Stage 6 (D3): InvoiceBalances - the crafted PaidAmount has no allocation behind it
                model.PaymentType.ShouldBe("آجل جزئي");
                model.Received.ShouldBeNull("purchases have no received field");
                model.Change.ShouldBeNull("purchases have no change field");
                model.Title.ShouldBe("فاتورة شراء");
                model.Customer.ShouldBe("مورد");
            }
        }
        finally { Cleanup(h, f); }
    }
}
