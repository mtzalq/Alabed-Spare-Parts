// GATE EXTRA TEST (test engineer, wip33) — the flagged archive asymmetry, confirmed at runtime:
// a VOIDED purchase invoice is not previewable (gateway returns null → "مش متاحة دلوقتي"),
// while a VOIDED sales invoice still previews with a "فاتورة ملغية" footer.
// Documents CURRENT behavior; whether voided purchases should preview like sales is a spec question.
using Microsoft.Extensions.DependencyInjection;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.History;
using Alabed.Presentation.Core.Sales;
using Alabed.Printing;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

public class HistoryPreviewParityTests
{
    sealed class FakePrinter : IInvoicePrinter
    {
        public InvoicePrintModel? Previewed;
        public void Preview(InvoicePrintModel model) => Previewed = model;
        public void PrintSilent(InvoicePrintModel model) { }
    }

    [Fact]
    public async Task Voided_purchase_and_sales_both_preview_read_only_with_the_cancelled_marking()
    {
        var f = Path.Combine(Path.GetTempPath(), $"alabed-hist-{Guid.NewGuid():N}.db");
        var h = AppHost.Build(f, training: false);
        try
        {
            await AppHost.InitializeDatabaseAsync(h.Services);
            Guid product, productUnit, warehouse, supplier, customer, purchaseId, saleId;
            string purchaseNumber, saleNumber;
            using (var s = h.Services.CreateScope())
            {
                var sp = s.ServiceProvider;
                await sp.GetRequiredService<SettingsService>().SetTrackInventoryAsync(true);
                var cat = sp.GetRequiredService<CatalogService>();
                var unit = await cat.CreateUnitAsync("قطعة");
                warehouse = await cat.CreateWarehouseAsync("الرئيسي");
                supplier = await cat.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
                customer = await cat.CreatePartyAsync("C1", "عميل", PartyType.Customer);
                product = await cat.CreateProductAsync("P1", "بلية", unit);
                productUnit = (await sp.GetRequiredService<ICatalogRepository>().GetProductWithUnitsAsync(product))!.Units.First().Id;

                var purchases = sp.GetRequiredService<PurchaseInvoiceService>();
                purchaseId = await purchases.CreateDraftAsync(new CreatePurchaseInvoiceInput(
                    new DateOnly(2026, 11, 30), supplier, null, warehouse, null, null,
                    [new InvoiceLineInput(product, productUnit, 10m, 5m)]));
                await purchases.PostAsync(purchaseId);

                var sales = sp.GetRequiredService<SalesInvoiceService>();
                saleId = await sales.CreateDraftAsync(new CreateSalesInvoiceInput(
                    new DateOnly(2026, 11, 30), customer, null, warehouse, null, null,
                    [new InvoiceLineInput(product, productUnit, 5m, 10m)]));
                await sales.PostAsync(saleId, new PostSalesOptions());

                purchaseNumber = (await sp.GetRequiredService<IPurchaseInvoiceRepository>().GetWithLinesAsync(purchaseId))!.Number!;
                saleNumber = (await sp.GetRequiredService<ISalesInvoiceRepository>().GetWithLinesAsync(saleId))!.Number!;
            }

            using (var s = h.Services.CreateScope())
            {
                var sp = s.ServiceProvider;
                // Void the sale first (restores stock) so the purchase void is not stock-blocked.
                await sp.GetRequiredService<SalesInvoiceService>().VoidAsync(saleId, "فاتورة غلط");
                await sp.GetRequiredService<PurchaseInvoiceService>().VoidAsync(purchaseId, "فاتورة غلط");
            }

            var gw = new ScopedInvoiceHistoryGateway(
                h.Services.GetRequiredService<IServiceScopeFactory>(),
                h.Services.GetRequiredService<ISalesInvoiceGateway>(),
                h.Services.GetRequiredService<Alabed.Presentation.Core.Purchases.IPurchaseInvoiceGateway>());

            // Gateway level: voided purchase → null; voided sales → a renderable model.
            var pm = (await gw.BuildPostedPrintModelAsync(InvoiceHistoryKind.Purchases, purchaseId))!;
            pm.ShouldNotBeNull(); pm.Title.ShouldContain("ملغية"); pm.FooterNote!.ShouldContain("فاتورة ملغية"); pm.FooterNote.ShouldContain("فاتورة غلط");
            (await gw.BuildPostedPrintModelAsync(InvoiceHistoryKind.Sales, saleId)).ShouldNotBeNull();

            // Screen level: both rows preview read-only with the canceled marking.
            var printer = new FakePrinter();
            var date = new DateOnly(2026, 11, 30);

            var purchaseVm = new InvoiceHistoryViewModel(InvoiceHistoryKind.Purchases, gw) { Printer = printer };
            await purchaseVm.OpenInvoiceAsync(new InvoiceHistoryListRow(
                purchaseId, purchaseNumber, date, null, "مورد", Money.FromPounds(50), Money.FromPounds(0), DocumentStatus.Voided));
            printer.Previewed.ShouldNotBeNull();
            printer.Previewed!.FooterNote!.ShouldContain("فاتورة ملغية");
            printer.Previewed.FooterNote!.Split("فاتورة ملغية").Length.ShouldBe(2);   // marked once, not doubled
            purchaseVm.IsError.ShouldBeFalse();

            var salesVm = new InvoiceHistoryViewModel(InvoiceHistoryKind.Sales, gw) { Printer = printer };
            await salesVm.OpenInvoiceAsync(new InvoiceHistoryListRow(
                saleId, saleNumber, date, null, "عميل", Money.FromPounds(50), Money.FromPounds(0), DocumentStatus.Voided));
            printer.Previewed.ShouldNotBeNull();
            printer.Previewed!.FooterNote.ShouldContain("فاتورة ملغية");
            salesVm.IsError.ShouldBeFalse();
        }
        finally
        {
            h.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            foreach (var x in new[] { f, f + "-wal", f + "-shm" }) if (File.Exists(x)) File.Delete(x);
        }
    }
}
