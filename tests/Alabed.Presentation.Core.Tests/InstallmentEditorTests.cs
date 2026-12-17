using Alabed.Application;
using Microsoft.Extensions.DependencyInjection;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.Sales;
using Shouldly;
using Xunit;

public class InstallmentEditorTests
{
    [Fact]
    public void Equal_split_puts_the_remainder_on_the_last_installment()
    {
        var p = InstallmentPlan.Split(Money.FromPiastres(100000), 3, new DateOnly(2026, 12, 31));
        p.Select(x => x.Amount.Piastres).ShouldBe([33333L, 33333L, 33334L]);
        p.Sum(x => x.Amount.Piastres).ShouldBe(100000);
        p[1].Due.ShouldBe(new DateOnly(2027, 1, 31));
        p[2].Due.ShouldBe(new DateOnly(2027, 2, 28));
        InstallmentPlan.Split(Money.FromPiastres(1000), 2, new DateOnly(2026, 12, 1), 3)[1].Due.ShouldBe(new DateOnly(2027, 3, 1));
    }

    [Fact]
    public async Task Gateway_sets_the_schedule_replaces_it_and_refuses_a_fully_paid_invoice()
    {
        var file = Path.Combine(Path.GetTempPath(), $"alabed-{Guid.NewGuid():N}.db");
        try
        {
            using var host = AppHost.Build(file);
            await AppHost.InitializeDatabaseAsync(host.Services);
            Guid cust, invoice, paidInvoice;
            using (var s = host.Services.CreateScope())
            {
                var sp = s.ServiceProvider; var cat = sp.GetRequiredService<CatalogService>();
                var wh = await cat.CreateWarehouseAsync("الرئيسي");
                var unit = await cat.CreateUnitAsync("قطعة");
                cust = await cat.CreatePartyAsync("C1", "عميل", PartyType.Customer);
                var sup = await cat.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
                var prod = await cat.CreateProductAsync("P1", "بلية", unit);
                var pu = (await sp.GetRequiredService<Alabed.Application.Abstractions.ICatalogRepository>().GetProductWithUnitsAsync(prod))!.Units.First().Id;
                var pid = await sp.GetRequiredService<PurchaseInvoiceService>().CreateDraftAsync(new CreatePurchaseInvoiceInput(
                    new DateOnly(2026, 11, 1), sup, null, wh, null, null, [new InvoiceLineInput(prod, pu, 10m, 5m)]));
                await sp.GetRequiredService<PurchaseInvoiceService>().PostAsync(pid);
                var sales = sp.GetRequiredService<SalesInvoiceService>();
                invoice = await sales.CreateDraftAsync(new CreateSalesInvoiceInput(new DateOnly(2026, 11, 3), cust, null, wh, null, null, [new InvoiceLineInput(prod, pu, 1m, 1000m)]));
                await sales.PostAsync(invoice, new PostSalesOptions());
                paidInvoice = await sales.CreateDraftAsync(new CreateSalesInvoiceInput(new DateOnly(2026, 11, 3), cust, null, wh, null, null, [new InvoiceLineInput(prod, pu, 1m, 100m)]));
                await sales.PostAsync(paidInvoice, new PostSalesOptions());
                var method = await cat.CreatePaymentMethodAsync("خزينة اختبار");
                // Stage 6 (D3): a receipt with no allocations is now spread over the customer's oldest
                // invoice by default. This test is about ApplyCreditAsync, so the receipt is asked to stay
                // unallocated credit, exactly like the vouchers screen before the change.
                await sp.GetRequiredService<PaymentService>().CreateAsync(new DateOnly(2026, 11, 2), cust,
                    PaymentDirection.Receipt, 100m, method, [], autoAllocate: false);
                await sp.GetRequiredService<PaymentService>().ApplyCreditAsync(cust, DocumentKind.SalesInvoice, paidInvoice);
            }
            var gw = new ScopedSalesInvoiceGateway(host.Services.GetRequiredService<IServiceScopeFactory>());
            (await gw.GetInstallmentBasisAsync(invoice))!.Value.ToPounds().ShouldBe(1000m);
            (await gw.GetInstallmentBasisAsync(paidInvoice)).ShouldBeNull();

            await gw.SetInstallmentsAsync(invoice, InstallmentPlan.Split(Money.FromPounds(1000m), 3, new DateOnly(2026, 12, 3)));
            await gw.SetInstallmentsAsync(invoice, InstallmentPlan.Split(Money.FromPounds(1000m), 4, new DateOnly(2026, 12, 3)));
            using var s2 = host.Services.CreateScope();
            var rows = await s2.ServiceProvider.GetRequiredService<InstallmentService>().GetScheduleAsync(invoice);
            rows.Count.ShouldBe(4);
            rows.Sum(r => r.Amount.Piastres).ShouldBe(100000);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); if (File.Exists(file)) File.Delete(file); }
    }
}
