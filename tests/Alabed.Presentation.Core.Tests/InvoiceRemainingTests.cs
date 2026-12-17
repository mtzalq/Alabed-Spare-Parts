using Microsoft.Extensions.DependencyInjection;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Returns;
using Shouldly;
using Xunit;

namespace Alabed.Presentation.Core.Tests;

/// <summary>
/// Stage 6 (D3): "المتبقي" on one invoice is total - payments allocated to it - posted returns linked to it,
/// the same arithmetic the aging report and the statement use. A customer who brought goods back must not
/// still be asked for that money, and an invoice that came back in full is closed even though nothing was paid.
/// </summary>
public class InvoiceRemainingTests
{
    private sealed record Fixture(Guid Customer, Guid Supplier, Guid Product, Guid Unit, Guid Warehouse);

    private static async Task<Fixture> SeedAsync(IServiceProvider sp)
    {
        var cat = sp.GetRequiredService<CatalogService>();
        var wh = await cat.CreateWarehouseAsync("الرئيسي");
        var unit = await cat.CreateUnitAsync("قطعة");
        var cust = await cat.CreatePartyAsync("C1", "عميل", PartyType.Customer);
        var sup = await cat.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        var prod = await cat.CreateProductAsync("P1", "بلية", unit);
        var pu = (await sp.GetRequiredService<ICatalogRepository>().GetProductWithUnitsAsync(prod))!.Units.First().Id;
        var pid = await sp.GetRequiredService<PurchaseInvoiceService>().CreateDraftAsync(new CreatePurchaseInvoiceInput(
            new DateOnly(2026, 11, 1), sup, null, wh, null, null, [new InvoiceLineInput(prod, pu, 10m, 5m)]));
        await sp.GetRequiredService<PurchaseInvoiceService>().PostAsync(pid);
        return new Fixture(cust, sup, prod, pu, wh);
    }

    /// <summary>One posted sale of 5 x 200.00 = 1000.00.</summary>
    private static async Task<Guid> SellAsync(IServiceProvider sp, Fixture f)
    {
        var sales = sp.GetRequiredService<SalesInvoiceService>();
        var id = await sales.CreateDraftAsync(new CreateSalesInvoiceInput(new DateOnly(2026, 11, 3), f.Customer, null,
            f.Warehouse, null, null, [new InvoiceLineInput(f.Product, f.Unit, 5m, 200m)]));
        await sales.PostAsync(id, new PostSalesOptions());
        return id;
    }

    /// <summary>A posted return linked to the invoice, at the original line's price.</summary>
    private static async Task<Guid> ReturnAsync(IServiceProvider sp, Guid invoiceId, Fixture f, decimal qty)
    {
        var line = (await sp.GetRequiredService<ISalesInvoiceRepository>().GetWithLinesAsync(invoiceId))!.Lines.Single();
        var returns = sp.GetRequiredService<SalesReturnService>();
        var id = await returns.CreateDraftAsync(new CreateSalesReturnInput(new DateOnly(2026, 11, 4), f.Customer, null,
            invoiceId, null, [new SalesReturnLineInput(line.Id, f.Product, f.Unit, qty, null)]));
        await returns.PostAsync(id, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع اختبار"));
        return id;
    }

    [Fact]
    public async Task A_linked_return_comes_off_the_remaining_in_the_screen_the_print_and_the_gate()
    {
        var file = Path.Combine(Path.GetTempPath(), $"alabed-{Guid.NewGuid():N}.db");
        try
        {
            using var host = AppHost.Build(file);
            await AppHost.InitializeDatabaseAsync(host.Services);
            Guid invoice;
            using (var s = host.Services.CreateScope())
            {
                var sp = s.ServiceProvider;
                var f = await SeedAsync(sp);
                invoice = await SellAsync(sp, f);
                await ReturnAsync(sp, invoice, f, 1m);   // 200.00 back out of 1000.00
            }

            var gw = new ScopedSalesInvoiceGateway(host.Services.GetRequiredService<IServiceScopeFactory>());
            var expected = Alabed.Presentation.Core.Sales.Fmt.Money(Money.FromPounds(800m));

            var print = await gw.BuildPostedPrintModelAsync(invoice);
            print.ShouldNotBeNull();
            print!.Remaining.ShouldBe(expected);
            print.Paid.ShouldBe(Alabed.Presentation.Core.Sales.Fmt.Money(Money.FromPounds(0m)));   // nothing was paid

            var offer = await gw.GetCreditOfferAsync(invoice);
            offer.ShouldNotBeNull();
            offer!.Value.Outstanding.Piastres.ShouldBe(80000);

            // Stage 6 (D3): the basis is what is still owed, and a schedule has to sum to it.
            var basis = await gw.GetInstallmentBasisAsync(invoice);
            basis.ShouldNotBeNull();
            basis!.Value.Piastres.ShouldBe(80000);
            var due = new DateOnly(2026, 12, 3);
            await Should.ThrowAsync<DomainException>(() =>
                gw.SetInstallmentsAsync(invoice, [(due, Money.FromPounds(1000m))]));
            await gw.SetInstallmentsAsync(invoice, [(due, Money.FromPounds(800m))]);
        }
        finally { TryDelete(file); }
    }

    [Fact]
    public async Task A_fully_returned_invoice_is_closed_and_refuses_a_schedule()
    {
        var file = Path.Combine(Path.GetTempPath(), $"alabed-{Guid.NewGuid():N}.db");
        try
        {
            using var host = AppHost.Build(file);
            await AppHost.InitializeDatabaseAsync(host.Services);
            Guid invoice;
            using (var s = host.Services.CreateScope())
            {
                var sp = s.ServiceProvider;
                var f = await SeedAsync(sp);
                invoice = await SellAsync(sp, f);
                await ReturnAsync(sp, invoice, f, 5m);   // everything came back, nothing was paid

                var gw0 = new ScopedSalesInvoiceGateway(sp.GetRequiredService<IServiceScopeFactory>());
                (await gw0.GetCreditOfferAsync(invoice))!.Value.Outstanding.Piastres.ShouldBe(0);

                await Should.ThrowAsync<DomainException>(() => sp.GetRequiredService<InstallmentService>()
                    .SetScheduleAsync(invoice, [new InstallmentInput(new DateOnly(2026, 12, 3), 1000m)]));
            }

            var gw = new ScopedSalesInvoiceGateway(host.Services.GetRequiredService<IServiceScopeFactory>());
            (await gw.GetInstallmentBasisAsync(invoice)).ShouldBeNull();
            var print = await gw.BuildPostedPrintModelAsync(invoice);
            print.ShouldNotBeNull();
            print!.Remaining.ShouldBe(Alabed.Presentation.Core.Sales.Fmt.Money(Money.Zero));
        }
        finally { TryDelete(file); }
    }

    [Fact]
    public async Task A_linked_purchase_return_comes_off_the_remaining_on_the_printed_purchase()
    {
        var file = Path.Combine(Path.GetTempPath(), $"alabed-{Guid.NewGuid():N}.db");
        try
        {
            using var host = AppHost.Build(file);
            await AppHost.InitializeDatabaseAsync(host.Services);
            Guid purchase;
            using (var s = host.Services.CreateScope())
            {
                var sp = s.ServiceProvider;
                var f = await SeedAsync(sp);
                var purchases = sp.GetRequiredService<PurchaseInvoiceService>();
                purchase = await purchases.CreateDraftAsync(new CreatePurchaseInvoiceInput(new DateOnly(2026, 11, 5), f.Supplier,
                    null, f.Warehouse, null, null, [new InvoiceLineInput(f.Product, f.Unit, 5m, 200m)]));
                await purchases.PostAsync(purchase);

                var line = (await sp.GetRequiredService<IPurchaseInvoiceRepository>().GetWithLinesAsync(purchase))!.Lines.Single();
                var returns = sp.GetRequiredService<PurchaseReturnService>();
                var rid = await returns.CreateDraftAsync(new CreatePurchaseReturnInput(new DateOnly(2026, 11, 6), f.Supplier,
                    null, purchase, null, [new SalesReturnLineInput(line.Id, f.Product, f.Unit, 1m, null)]));
                await returns.PostAsync(rid, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع شراء"));
            }

            var gw = new ScopedPurchaseInvoiceGateway(host.Services.GetRequiredService<IServiceScopeFactory>());
            var print = await gw.BuildPostedPrintModelAsync(purchase);
            print.ShouldNotBeNull();
            print!.Remaining.ShouldBe(Alabed.Presentation.Core.Sales.Fmt.Money(Money.FromPounds(800m)));
        }
        finally { TryDelete(file); }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* temp file */ }
    }
}
