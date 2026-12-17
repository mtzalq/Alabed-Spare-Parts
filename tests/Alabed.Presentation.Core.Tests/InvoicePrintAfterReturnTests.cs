using Microsoft.Extensions.DependencyInjection;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Returns;
using Alabed.Printing;
using Shouldly;
using Xunit;

namespace Alabed.Presentation.Core.Tests;

/// <summary>
/// Renders the printed invoice after a linked return, through the real gateway and the real print engine, to a
/// PDF on disk. Used to eyeball the sheet (1,000.00 sold, 200.00 returned, 800.00 still due) without the app.
/// </summary>
public class InvoicePrintAfterReturnTests
{
    [Fact]
    public async Task The_printed_invoice_shows_what_is_still_owed_after_a_return()
    {
        var file = Path.Combine(Path.GetTempPath(), $"alabed-{Guid.NewGuid():N}.db");
        var pdf = "/tmp/invoice-after-return.pdf";
        try
        {
            using var host = AppHost.Build(file);
            await AppHost.InitializeDatabaseAsync(host.Services);
            Guid invoice;
            using (var s = host.Services.CreateScope())
            {
                var sp = s.ServiceProvider;
                var cat = sp.GetRequiredService<CatalogService>();
                var wh = await cat.CreateWarehouseAsync("الرئيسي");
                var unit = await cat.CreateUnitAsync("قطعة");
                var cust = await cat.CreatePartyAsync("C1", "أحمد مصطفى", PartyType.Customer);
                var sup = await cat.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
                var prod = await cat.CreateProductAsync("P1", "بلية", unit);
                var pu = (await sp.GetRequiredService<ICatalogRepository>().GetProductWithUnitsAsync(prod))!.Units.First().Id;
                var pid = await sp.GetRequiredService<PurchaseInvoiceService>().CreateDraftAsync(new CreatePurchaseInvoiceInput(
                    new DateOnly(2026, 11, 1), sup, null, wh, null, null, [new InvoiceLineInput(prod, pu, 10m, 5m)]));
                await sp.GetRequiredService<PurchaseInvoiceService>().PostAsync(pid);

                var sales = sp.GetRequiredService<SalesInvoiceService>();
                invoice = await sales.CreateDraftAsync(new CreateSalesInvoiceInput(new DateOnly(2026, 11, 3), cust, null,
                    wh, null, null, [new InvoiceLineInput(prod, pu, 5m, 200m)]));
                await sales.PostAsync(invoice, new PostSalesOptions());

                var line = (await sp.GetRequiredService<ISalesInvoiceRepository>().GetWithLinesAsync(invoice))!.Lines.Single();
                var returns = sp.GetRequiredService<SalesReturnService>();
                var rid = await returns.CreateDraftAsync(new CreateSalesReturnInput(new DateOnly(2026, 11, 4), cust, null,
                    invoice, null, [new SalesReturnLineInput(line.Id, prod, pu, 1m, null)]));
                await returns.PostAsync(rid, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع"));
            }

            var gw = new ScopedSalesInvoiceGateway(host.Services.GetRequiredService<IServiceScopeFactory>());
            var model = await gw.BuildPostedPrintModelAsync(invoice);
            model.ShouldNotBeNull();
            model!.Remaining.ShouldBe(Alabed.Presentation.Core.Sales.Fmt.Money(Money.FromPounds(800m)));

            using (var font = File.OpenRead(Path.Combine(RepoRoot(), "Alabed.Presentation", "Assets", "Fonts", "Cairo.ttf")))
                InvoicePrint.RegisterFont(font);
            File.WriteAllBytes(pdf, InvoicePrint.Pdf(model, PaperKind.A5, "Cairo"));
            new FileInfo(pdf).Length.ShouldBeGreaterThan(1000);
        }
        finally
        {
            try { if (File.Exists(file)) File.Delete(file); } catch { /* temp */ }
        }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "Alabed.Presentation"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
}
