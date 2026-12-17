using Microsoft.Extensions.DependencyInjection;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.History;
using Alabed.Printing;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>Purchase print correctness: header discount AND extra charges together. The printed rows must explain the net
/// (subtotal - discount + charges = net) for the posted and the canceled document, and the grand total is never lowered.</summary>
public class PurchasePrintChargesTests
{
    static long P(string t) => (long)Math.Round(decimal.Parse(t.Replace(",", ""), System.Globalization.CultureInfo.InvariantCulture) * 100);

    [Fact]
    public async Task Posted_and_canceled_purchase_models_show_charges_and_the_rows_add_up_with_a_header_discount()
    {
        var f = Path.Combine(Path.GetTempPath(), $"alabed-pc-{Guid.NewGuid():N}.db");
        var h = AppHost.Build(f, training: false);
        try
        {
            await AppHost.InitializeDatabaseAsync(h.Services);
            Guid id, none;
            using (var s = h.Services.CreateScope())
            {
                var sp = s.ServiceProvider;
                await sp.GetRequiredService<SettingsService>().SetTrackInventoryAsync(true);
                var cat = sp.GetRequiredService<CatalogService>();
                var unit = await cat.CreateUnitAsync("قطعة");
                var wh = await cat.CreateWarehouseAsync("الرئيسي");
                var sup = await cat.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
                var prod = await cat.CreateProductAsync("P1", "بلية", unit);
                var pu = (await sp.GetRequiredService<ICatalogRepository>().GetProductWithUnitsAsync(prod))!.Units.First().Id;
                var svc = sp.GetRequiredService<PurchaseInvoiceService>();
                // lines 10 x 10 = 100.00; header discount 10.00 (amount); charges 7.00 -> net 97.00
                id = await svc.CreateDraftAsync(new CreatePurchaseInvoiceInput(new DateOnly(2026, 11, 30), sup, null, wh, null, null,
                    [new InvoiceLineInput(prod, pu, 10m, 10m)], OtherCharges: 7m, InvoiceDiscountKind: DiscountKind.Amount, InvoiceDiscountValue: 10m));
                await svc.PostAsync(id);
                none = Guid.NewGuid();
            }
            var gw = new ScopedInvoiceHistoryGateway(h.Services.GetRequiredService<IServiceScopeFactory>(),
                h.Services.GetRequiredService<Alabed.Presentation.Core.Sales.ISalesInvoiceGateway>(),
                h.Services.GetRequiredService<Alabed.Presentation.Core.Purchases.IPurchaseInvoiceGateway>());

            void Check(InvoicePrintModel m)
            {
                P(m.Subtotal).ShouldBe(10000); P(m.DiscountAmount).ShouldBe(1000); P(m.OtherCharges!).ShouldBe(700);
                P(m.Net).ShouldBe(9700);   // grand total preserved, not lowered to hide the fee
                (P(m.Subtotal) - P(m.DiscountAmount) + P(m.OtherCharges!)).ShouldBe(P(m.Net));
                InvoicePrint.PaymentLines(m).Select(x => x.Label).ShouldContain("مصاريف إضافية");
            }
            var posted = (await gw.BuildPostedPrintModelAsync(InvoiceHistoryKind.Purchases, id))!;
            Check(posted); posted.Title.ShouldBe("فاتورة شراء");

            using (var s = h.Services.CreateScope())
                await s.ServiceProvider.GetRequiredService<PurchaseInvoiceService>().VoidAsync(id, "فاتورة غلط");
            var canceled = (await gw.BuildPostedPrintModelAsync(InvoiceHistoryKind.Purchases, id))!;
            Check(canceled); canceled.Title.ShouldContain("ملغية"); canceled.FooterNote!.ShouldContain("فاتورة ملغية");
        }
        finally
        {
            h.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            foreach (var x in new[] { f, f + "-wal", f + "-shm" }) if (File.Exists(x)) File.Delete(x);
        }
    }
}
