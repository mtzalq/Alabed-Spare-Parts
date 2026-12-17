using Microsoft.Extensions.DependencyInjection;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Returns;
using Alabed.Presentation.Core.Vouchers;
using Shouldly;
using Xunit;

namespace Alabed.Presentation.Core.Tests;

/// <summary>
/// Stage 9 (D17/D1): the voucher the printer gets, and the void that respects allocation. Both go through the real
/// gateways on a real database, because that is where the screen used to lose the money.
/// </summary>
public class VoucherPrintAndVoidTests
{
    [Fact]
    public async Task The_voucher_print_data_carries_the_amount_the_method_and_the_balance_before_and_after()
    {
        var file = Path.Combine(Path.GetTempPath(), $"alabed-{Guid.NewGuid():N}.db");
        try
        {
            using var host = AppHost.Build(file);
            await AppHost.InitializeDatabaseAsync(host.Services);
            Guid paymentId;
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
                    new DateOnly(2026, 11, 1), sup, null, wh, null, null, [new InvoiceLineInput(prod, pu, 20m, 5m)]));
                await sp.GetRequiredService<PurchaseInvoiceService>().PostAsync(pid);
                var sales = sp.GetRequiredService<SalesInvoiceService>();
                var inv = await sales.CreateDraftAsync(new CreateSalesInvoiceInput(new DateOnly(2026, 11, 3), cust, null,
                    wh, null, null, [new InvoiceLineInput(prod, pu, 5m, 200m)]));
                await sales.PostAsync(inv, new PostSalesOptions());
                var method = await cat.CreatePaymentMethodAsync("خزينة");
                paymentId = await sp.GetRequiredService<PaymentService>().CreateAsync(new DateOnly(2026, 11, 5), cust,
                    PaymentDirection.Receipt, 700m, method, [new AllocationInput(DocumentKind.SalesInvoice, inv, 500m)]);
            }

            var gw = new ScopedVouchersGateway(host.Services.GetRequiredService<IServiceScopeFactory>());
            var data = await gw.PrintDataAsync(paymentId);
            data.ShouldNotBeNull();
            data!.Direction.ShouldBe(PaymentDirection.Receipt);
            data.PartyName.ShouldBe("أحمد مصطفى");
            data.Amount.Piastres.ShouldBe(70000);
            data.MethodName.ShouldBe("خزينة");
            data.Status.ShouldBe(DocumentStatus.Posted);
            data.Number.ShouldNotBeNullOrWhiteSpace();
            // Stage 11.2: the voucher prints the balance before and after it, from the same statement line.
            data.PartyBalanceBefore.Piastres.ShouldBe(100000);
            data.PartyBalanceAfter.Piastres.ShouldBe(30000);
            data.VoidReason.ShouldBeNull();
        }
        finally { TryDelete(file); }
    }

    [Fact]
    public async Task Voiding_one_invoice_keeps_the_shared_receipt_and_only_reverses_its_own_allocation()
    {
        var file = Path.Combine(Path.GetTempPath(), $"alabed-{Guid.NewGuid():N}.db");
        try
        {
            using var host = AppHost.Build(file);
            await AppHost.InitializeDatabaseAsync(host.Services);
            Guid first, second;
            using (var s = host.Services.CreateScope())
            {
                var sp = s.ServiceProvider;
                var cat = sp.GetRequiredService<CatalogService>();
                var wh = await cat.CreateWarehouseAsync("الرئيسي");
                var unit = await cat.CreateUnitAsync("قطعة");
                var cust = await cat.CreatePartyAsync("C1", "عميل", PartyType.Customer);
                var sup = await cat.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
                var prod = await cat.CreateProductAsync("P1", "بلية", unit);
                var pu = (await sp.GetRequiredService<ICatalogRepository>().GetProductWithUnitsAsync(prod))!.Units.First().Id;
                var pid = await sp.GetRequiredService<PurchaseInvoiceService>().CreateDraftAsync(new CreatePurchaseInvoiceInput(
                    new DateOnly(2026, 11, 1), sup, null, wh, null, null, [new InvoiceLineInput(prod, pu, 40m, 5m)]));
                await sp.GetRequiredService<PurchaseInvoiceService>().PostAsync(pid);
                var sales = sp.GetRequiredService<SalesInvoiceService>();
                first = await sales.CreateDraftAsync(new CreateSalesInvoiceInput(new DateOnly(2026, 11, 3), cust, null,
                    wh, null, null, [new InvoiceLineInput(prod, pu, 5m, 200m)]));
                await sales.PostAsync(first, new PostSalesOptions());
                second = await sales.CreateDraftAsync(new CreateSalesInvoiceInput(new DateOnly(2026, 11, 4), cust, null,
                    wh, null, null, [new InvoiceLineInput(prod, pu, 5m, 200m)]));
                await sales.PostAsync(second, new PostSalesOptions());

                // One receipt paying 300.00 on the first invoice and 300.00 on the second.
                var method = await cat.CreatePaymentMethodAsync("خزينة");
                await sp.GetRequiredService<PaymentService>().CreateAsync(new DateOnly(2026, 11, 5), cust,
                    PaymentDirection.Receipt, 600m, method,
                    [new AllocationInput(DocumentKind.SalesInvoice, first, 300m), new AllocationInput(DocumentKind.SalesInvoice, second, 300m)]);
            }

            var gw = new ScopedSalesInvoiceGateway(host.Services.GetRequiredService<IServiceScopeFactory>());
            (await gw.HasPaymentsAsync(first)).ShouldBeTrue();
            await gw.VoidAsync(first, "صنف غلط");

            using (var s = host.Services.CreateScope())
            {
                var sp = s.ServiceProvider;
                // The second invoice keeps its allocation: 1000 - 300 = 700 still due, and it is untouched.
                (await sp.GetRequiredService<InvoiceBalances>().RemainingAsync(DocumentKind.SalesInvoice, second))
                    .Piastres.ShouldBe(70000);
                // The voided invoice owes nothing.
                (await sp.GetRequiredService<InvoiceBalances>().RemainingAsync(DocumentKind.SalesInvoice, first))
                    .Piastres.ShouldBe(0);
            }
        }
        finally { TryDelete(file); }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* temp file */ }
    }
}
