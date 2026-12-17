// GATE EXTRA TEST (test engineer, wip35) — REGRESSION FOR THE PENDING WPF PRINT CORRECTION.
// Backend flag (relayed by Main 4:26): the purchase print breakdown omits OtherCharges while the Net
// includes them, so الإجمالي − خصم ≠ الصافي on paper with no explanation. WPF is adding an explicit
// charges row. This test is RED until that correction lands: it asks the RENDERED PDF (pdftotext,
// same pattern as T-PRN-04b) to show the charges amount, on a live-posted and on a canceled invoice.
// Model-value checks stay as supporting evidence; the rendered numbers are the proof.
// Arabic strings are asserted on the model only (pdftotext mangles RTL shaping); numbers in the PDF.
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

public class PurchasePrintChargesExtraTests
{
    // 10 × 5.00 = 50.00, line discount 10% → line total 45.00, invoice discount 3.00, charges 8.00 → net 50.00.
    // 8.00 is chosen to collide with no other figure on the page.
    const string SubtotalText = "45.00", DiscountText = "3.00", ChargesText = "8.00", NetText = "50.00";

    static string? FontFile => new[] { "/usr/share/fonts/truetype/noto/NotoNaskhArabic-Regular.ttf" }.FirstOrDefault(File.Exists);
    static void Reg()
    {
        using var s = File.OpenRead(FontFile!); InvoicePrint.RegisterFont(s);
        using var b = File.OpenRead("/usr/share/fonts/truetype/noto/NotoNaskhArabic-Bold.ttf"); InvoicePrint.RegisterFont(b);
    }

    static string? PdfText(byte[] pdf)
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"rw-charges-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(tmp, pdf);
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo("pdftotext", $"\"{tmp}\" -") { RedirectStandardOutput = true, UseShellExecute = false };
            using var pr = System.Diagnostics.Process.Start(psi)!; var text = pr.StandardOutput.ReadToEnd(); pr.WaitForExit(); return text;
        }
        catch (System.ComponentModel.Win32Exception) { return null; }   // no pdftotext: render assertions skip
        finally { File.Delete(tmp); }
    }

    private async Task<(ScopedInvoiceHistoryGateway Gw, Guid PurchaseId)> SeedPostedPurchase(string f, bool voidIt)
    {
        var h = AppHost.Build(f, training: false);
        await AppHost.InitializeDatabaseAsync(h.Services);
        Guid purchaseId;
        using (var s = h.Services.CreateScope())
        {
            var sp = s.ServiceProvider;
            await sp.GetRequiredService<SettingsService>().SetTrackInventoryAsync(true);
            var cat = sp.GetRequiredService<CatalogService>();
            var unit = await cat.CreateUnitAsync("قطعة");
            var warehouse = await cat.CreateWarehouseAsync("الرئيسي");
            var supplier = await cat.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
            var product = await cat.CreateProductAsync("P1", "بلية", unit);
            var productUnit = (await sp.GetRequiredService<ICatalogRepository>().GetProductWithUnitsAsync(product))!.Units.First().Id;
            var purchases = sp.GetRequiredService<PurchaseInvoiceService>();
            purchaseId = await purchases.CreateDraftAsync(new CreatePurchaseInvoiceInput(
                new DateOnly(2026, 11, 30), supplier, null, warehouse, null, null,
                [new InvoiceLineInput(product, productUnit, 10m, 5m, DiscountKind.Percentage, 10m)],
                OtherCharges: 8m, InvoiceDiscountKind: DiscountKind.Amount, InvoiceDiscountValue: 3m));
            await purchases.PostAsync(purchaseId);

            var inv = (await sp.GetRequiredService<IPurchaseInvoiceRepository>().GetWithLinesAsync(purchaseId))!;
            inv.Lines.Single().LineTotal.Piastres.ShouldBe(4500);       // line discount applied
            inv.DiscountAmount.Piastres.ShouldBe(300);                  // invoice-level discount
            inv.OtherCharges.Piastres.ShouldBe(800);
            inv.GrandTotal.Piastres.ShouldBe(5000);                     // 45 − 3 + 8
            inv.PaidAmount.Piastres.ShouldBe(0);

            if (voidIt) await purchases.VoidAsync(purchaseId, "فاتورة غلط");
        }
        var gw = new ScopedInvoiceHistoryGateway(
            h.Services.GetRequiredService<IServiceScopeFactory>(),
            h.Services.GetRequiredService<ISalesInvoiceGateway>(),
            h.Services.GetRequiredService<Alabed.Presentation.Core.Purchases.IPurchaseInvoiceGateway>());
        _host = h;
        return (gw, purchaseId);
    }
    private Microsoft.Extensions.Hosting.IHost? _host;

    [Fact]
    public async Task Posted_purchase_print_shows_the_charges_row_so_the_breakdown_adds_up_on_paper()
    {
        var f = Path.Combine(Path.GetTempPath(), $"alabed-charges-{Guid.NewGuid():N}.db");
        try
        {
            var (gw, id) = await SeedPostedPurchase(f, voidIt: false);
            var m = (await gw.BuildPostedPrintModelAsync(InvoiceHistoryKind.Purchases, id))!;

            // Model (supporting evidence): the arithmetic is right but today no field/row carries the 8.00.
            m.Subtotal.ShouldBe(SubtotalText);
            m.DiscountAmount.ShouldBe(DiscountText);
            m.Net.ShouldBe(NetText);
            m.Remaining.ShouldBe(NetText);
            (decimal.Parse(m.Subtotal) - decimal.Parse(m.DiscountAmount) + 8m).ShouldBe(decimal.Parse(m.Net));

            // Rendered proof: the charges amount must appear on the actual PDF on every paper size.
            if (FontFile is null) return;
            Reg();
            foreach (var paper in new[] { PaperKind.A5, PaperKind.Receipt80 })
            {
                var text = PdfText(InvoicePrint.Pdf(m, paper, "Noto Naskh Arabic"));
                if (text is null) return;
                text.ShouldContain(SubtotalText, customMessage: $"{paper}: subtotal missing");
                text.ShouldContain(NetText, customMessage: $"{paper}: net missing");
                text.ShouldContain(ChargesText, customMessage: $"{paper}: CHARGES ROW MISSING - the breakdown does not add up on paper (backend flag, WPF correction pending)");
            }
        }
        finally { Cleanup(f); }
    }

    [Fact]
    public async Task Canceled_purchase_print_keeps_the_cancelled_marking_and_still_shows_the_charges()
    {
        var f = Path.Combine(Path.GetTempPath(), $"alabed-charges-{Guid.NewGuid():N}.db");
        try
        {
            var (gw, id) = await SeedPostedPurchase(f, voidIt: true);
            var m = (await gw.BuildPostedPrintModelAsync(InvoiceHistoryKind.Purchases, id))!;

            // v36e canceled marking on the model: title + footer with the reason, exactly once.
            m.Title.ShouldContain("ملغية");
            m.FooterNote!.ShouldContain("فاتورة ملغية");
            m.FooterNote.ShouldContain("فاتورة غلط");
            m.FooterNote.Split("فاتورة ملغية").Length.ShouldBe(2);
            m.Net.ShouldBe(NetText);

            if (FontFile is null) return;
            Reg();
            var text = PdfText(InvoicePrint.Pdf(m, PaperKind.A5, "Noto Naskh Arabic"));
            if (text is null) return;
            text.ShouldContain(NetText, customMessage: "canceled preview lost the net");
            text.ShouldContain(ChargesText, customMessage: "A5: CHARGES ROW MISSING on the canceled preview (backend flag, WPF correction pending)");
        }
        finally { Cleanup(f); }
    }

    private void Cleanup(string f)
    {
        _host?.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var x in new[] { f, f + "-wal", f + "-shm" }) if (File.Exists(x)) File.Delete(x);
    }
}
