using Microsoft.Extensions.DependencyInjection;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.Purchases;
using Alabed.Presentation.Core.Sales;
using Shouldly;
using Xunit;

public class PurchaseVoidWithPaymentsUiTests
{
    // C2 purchase side through the production gateway: the plain void refuses while money is allocated, the
    // checkbox appears only after that refusal, and the second path voids the invoice with its allocation.
    [Fact]
    public async Task A_paid_purchase_voids_from_the_screen_only_after_the_refusal_offers_the_checkbox()
    {
        var file = Path.Combine(Path.GetTempPath(), $"alabed-{Guid.NewGuid():N}.db");
        try
        {
            using var host = AppHost.Build(file);
            await AppHost.InitializeDatabaseAsync(host.Services);
            await host.Services.GetRequiredService<Alabed.Presentation.Core.Settings.IInventorySettings>().SetTrackingAsync(true);
            Guid prod, pu;
            using (var s = host.Services.CreateScope())
            {
                var cat = s.ServiceProvider.GetRequiredService<CatalogService>();
                var unit = await cat.CreateUnitAsync("قطعة");
                await cat.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
                prod = await cat.CreateProductAsync("P1", "بلية", unit);
                pu = (await s.ServiceProvider.GetRequiredService<ICatalogRepository>().GetProductWithUnitsAsync(prod))!.Units.First().Id;
            }

            var vm = host.Services.GetRequiredService<PurchaseInvoiceViewModel>();
            await vm.LoadAsync();
            await vm.OpenSupplierPickerAsync();
            vm.PickSupplierCommand.Execute(vm.SupplierResults[0]);
            vm.AddProduct(new ProductHit(prod, pu, "بلية", "قطعة"));
            vm.Lines[0].QuantityText = "10"; vm.Lines[0].CostText = "100";
            vm.PaidText = "1000";
            await vm.SaveAndPostAsync();
            vm.PostedNumber.ShouldNotBeNull();
            vm.IsError.ShouldBeFalse();

            vm.OpenVoidDialogCommand.Execute(null);
            vm.VoidDialog.ShouldNotBeNull();
            vm.VoidDialog!.CanVoidWithPayments.ShouldBeFalse();   // nothing offered before the refusal

            vm.VoidDialog.Reason = "فاتورة بالخطأ";
            await vm.VoidDialog.ConfirmCommand.ExecuteAsync(null);
            vm.VoidDialog.ShouldNotBeNull();                      // still open: the plain void refused
            vm.VoidDialog!.IsError.ShouldBeTrue();
            vm.VoidDialog.CanVoidWithPayments.ShouldBeTrue();

            vm.VoidDialog.VoidWithPayments = true;
            vm.VoidDialog.CanConfirmWithPayments.ShouldBeTrue();
            await vm.VoidDialog.ConfirmCommand.ExecuteAsync(null);
            vm.VoidDialog.ShouldBeNull();

            using var s2 = host.Services.CreateScope();
            var repo = s2.ServiceProvider.GetRequiredService<IPurchaseInvoiceRepository>();
            var all = await repo.SearchAsync(null, null, null, null, null, 10);
            var inv = all.Single();
            inv.Status.ShouldBe(DocumentStatus.Voided);
            inv.PaidAmount.IsZero.ShouldBeTrue();
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); if (File.Exists(file)) File.Delete(file); }
    }
}
