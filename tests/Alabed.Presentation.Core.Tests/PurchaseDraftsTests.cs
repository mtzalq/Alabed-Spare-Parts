using Microsoft.Extensions.DependencyInjection;
using Alabed.Application;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.Purchases;
using Alabed.Presentation.Core.Sales;
using Shouldly;
using Xunit;

public class PurchaseDraftsTests
{
    [Fact]
    public async Task Purchase_drafts_save_update_reopen_post_and_delete_through_the_real_host()
    {
        var file = Path.Combine(Path.GetTempPath(), $"alabed-{Guid.NewGuid():N}.db");
        try
        {
            using var host = AppHost.Build(file);
            await AppHost.InitializeDatabaseAsync(host.Services);
            Guid prod, pu, prod2, pu2;
            using (var s = host.Services.CreateScope())
            {
                var cat = s.ServiceProvider.GetRequiredService<CatalogService>();
                var repo = s.ServiceProvider.GetRequiredService<Alabed.Application.Abstractions.ICatalogRepository>();
                var unit = await cat.CreateUnitAsync("قطعة");
                await cat.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
                prod = await cat.CreateProductAsync("P1", "بلية", unit); pu = (await repo.GetProductWithUnitsAsync(prod))!.Units.First().Id;
                prod2 = await cat.CreateProductAsync("P2", "كاوتش", unit); pu2 = (await repo.GetProductWithUnitsAsync(prod2))!.Units.First().Id;
            }
            var vm = host.Services.GetRequiredService<PurchaseInvoiceViewModel>();
            await vm.LoadAsync();
            vm.AddProduct(new ProductHit(prod, pu, "بلية", "قطعة")); vm.Lines[0].QuantityText = "4"; vm.Lines[0].CostText = "5";
            await vm.SaveDraftAsync(); vm.IsError.ShouldBeTrue(); vm.DraftCount.ShouldBe(0);          // a draft needs a supplier
            await vm.OpenSupplierPickerAsync(); vm.PickSupplierCommand.Execute(vm.SupplierResults[0]);
            vm.SupplierInvoiceNumber = "A-77"; vm.ShippingText = "10";
            await vm.SaveDraftAsync(); vm.IsError.ShouldBeFalse(vm.Message); vm.DraftCount.ShouldBe(1); vm.IsDraft.ShouldBeTrue();
            await vm.SaveDraftAsync(); vm.Message.ShouldContain("محفوظة قبل كده");
            vm.Lines[0].QuantityText = "6";
            await vm.SaveDraftAsync(); vm.Message.ShouldContain("اتحدّثت"); vm.DraftCount.ShouldBe(1);

            vm.NewInvoice(); vm.IsDraft.ShouldBeFalse(); vm.Lines.Count.ShouldBe(0);
            await vm.ToggleDraftListAsync(); vm.Drafts.Count.ShouldBe(1); vm.Drafts[0].Text.ShouldContain("مورد");
            await vm.OpenDraftAsync(vm.Drafts[0]);
            vm.IsError.ShouldBeFalse(vm.Message);
            vm.Lines.Count.ShouldBe(1); vm.Lines[0].QuantityText.ShouldBe("6"); vm.Lines[0].CostText.ShouldBe("5");
            vm.SupplierInvoiceNumber.ShouldBe("A-77"); vm.ShippingText.ShouldBe("10"); vm.SupplierId.ShouldNotBeNull();
            vm.Total.ToPounds().ShouldBe(40m);

            vm.AddProduct(new ProductHit(prod2, pu2, "كاوتش", "قطعة"));                          // unsaved edit on the open draft
            await vm.ToggleDraftListAsync(); await vm.OpenDraftAsync(vm.Drafts[0]);
            vm.IsConfirmingOpenDraft.ShouldBeTrue();                                             // asks, same as sales
            vm.CancelOpenDraftCommand.Execute(null);
            vm.RemoveLineCommand.Execute(vm.Lines[1]);
            await vm.SaveDraftAsync(); vm.IsDraftListOpen = false;

            await vm.SaveAndPostAsync();
            vm.IsError.ShouldBeFalse(vm.Message); vm.PostedNumber.ShouldNotBeNull();
            vm.DraftCount.ShouldBe(0);                                                           // the same draft was posted, no copy left

            vm.NewInvoice();
            await vm.OpenSupplierPickerAsync(); vm.PickSupplierCommand.Execute(vm.SupplierResults[0]);
            vm.AddProduct(new ProductHit(prod, pu, "بلية", "قطعة")); vm.Lines[0].CostText = "1";
            await vm.SaveDraftAsync(); vm.DraftCount.ShouldBe(1);
            await vm.ToggleDraftListAsync(); vm.SelectedDraft = vm.Drafts[0]; vm.AskDeleteDraftCommand.Execute(null);
            vm.IsConfirmingDeleteDraft.ShouldBeTrue();
            await vm.ConfirmDeleteDraftCommand.ExecuteAsync(null);
            vm.DraftCount.ShouldBe(0); vm.Lines.Count.ShouldBe(0);
        }
        finally { foreach (var f in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(file) + "*")) try { File.Delete(f); } catch { } }
    }
}
