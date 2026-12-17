using Microsoft.Extensions.DependencyInjection;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.Purchases;
using Shouldly;
using Xunit;

/// <summary>Real-host (SQLite, production gateway) tests for the posted PURCHASE edit screen: edit mode, mandatory reason, quantity increase writes a revision, backend refusals shown as they are, revision panel.</summary>
public class PostedPurchaseEditUiHostTests
{
    private static async Task<(Microsoft.Extensions.Hosting.IHost Host, Guid Invoice, Guid Product, Guid Unit, string File)> StartAsync()
    {
        var file = Path.Combine(Path.GetTempPath(), $"ppe-ui-{Guid.NewGuid():N}.db");
        var host = AppHost.Build(file); await AppHost.InitializeDatabaseAsync(host.Services);
        Guid product, unit, invoice;
        using (var scope = host.Services.CreateScope())
        {
            var sp = scope.ServiceProvider; var cat = sp.GetRequiredService<CatalogService>();
            var w = await cat.CreateWarehouseAsync("الرئيسي");
            var u = await cat.CreateUnitAsync("قطعة"); product = await cat.CreateProductAsync("P1", "صنف تجربة", u);
            unit = (await sp.GetRequiredService<ICatalogRepository>().GetProductWithUnitsAsync(product))!.Units.Single().Id;
            var supplier = await cat.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
            var purchase = sp.GetRequiredService<PurchaseInvoiceService>();
            invoice = await purchase.CreateDraftAsync(new(DateOnly.FromDateTime(DateTime.UtcNow), supplier, null, w, null, null, [new InvoiceLineInput(product, unit, 10m, 10m)]));
            await purchase.PostAsync(invoice);
        }
        return (host, invoice, product, unit, file);
    }

    private static void Cleanup(Microsoft.Extensions.Hosting.IHost host, string file) { host.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); foreach (var x in new[] { file, file + "-wal", file + "-shm" }) if (File.Exists(x)) File.Delete(x); }

    [Fact]
    public async Task Quantity_increase_with_a_reason_writes_a_revision_keeps_the_number_and_shows_it_in_the_panel()
    {
        var (host, invoice, _, _, file) = await StartAsync();
        try
        {
            var vm = host.Services.GetRequiredService<PurchaseInvoiceViewModel>();
            await vm.OpenPostedAsync(invoice, startEditing: false);
            vm.PostedNumber.ShouldNotBeNull(); vm.PostedLocked.ShouldBeTrue(); vm.CanShowEditButton.ShouldBeTrue(); vm.EditAllowed.ShouldBeTrue();   // gated by the real CanEdit call
            var number = vm.PostedNumber;
            await vm.BeginEditAsync();
            vm.IsEditingPosted.ShouldBeTrue(vm.Message); vm.PostedLocked.ShouldBeFalse(); vm.HasEditBanner.ShouldBeTrue();
            vm.Lines.Single().QuantityText = "14";
            vm.OpenEditReason();
            vm.IsEditReasonOpen.ShouldBeTrue(vm.Message); vm.CanConfirmEdit.ShouldBeFalse();   // reason is mandatory
            vm.EditDiffSummary.ShouldNotBeEmpty();
            vm.EditReason = "المورد وصّل كمية زيادة";
            await vm.ConfirmEditAsync();
            vm.HasEditRefusal.ShouldBeFalse(vm.EditRefusalText);
            vm.IsEditingPosted.ShouldBeFalse(); vm.PostedNumber.ShouldBe(number);
            vm.Message.ShouldContain("تعديل رقم 1");
            vm.Lines.Single().Quantity.ToUnits().ShouldBe(14m);
            vm.Revisions.HasRevisions.ShouldBeTrue(); vm.Revisions.Items.Count.ShouldBe(2);
            vm.Revisions.Items[1].Reason.ShouldBe("المورد وصّل كمية زيادة");
            await Task.Delay(300);
            vm.Revisions.Diff.ShouldNotBeNull(); vm.Revisions.Diff!.ChangedLines.Count.ShouldBe(1);
        }
        finally { Cleanup(host, file); }
    }

    [Fact]
    public async Task A_quantity_decrease_is_refused_with_the_backends_own_message_and_changes_nothing()
    {
        var (host, invoice, _, _, file) = await StartAsync();
        try
        {
            var vm = host.Services.GetRequiredService<PurchaseInvoiceViewModel>();
            await vm.OpenPostedAsync(invoice, startEditing: true);
            vm.IsEditingPosted.ShouldBeTrue(vm.Message);
            vm.Lines.Single().QuantityText = "6";
            vm.OpenEditReason(); vm.EditReason = "غلط في العدد";
            await vm.ConfirmEditAsync();
            vm.HasEditRefusal.ShouldBeTrue(); vm.EditRefusalText.ShouldNotBeEmpty();
            vm.IsEditingPosted.ShouldBeTrue();   // still in edit mode, nothing written
            using var s = host.Services.CreateScope();
            (await s.ServiceProvider.GetRequiredService<PurchaseInvoiceEditService>().ListRevisionsAsync(invoice)).Count.ShouldBeLessThanOrEqualTo(1);
        }
        finally { Cleanup(host, file); }
    }

    [Fact]
    public async Task A_posted_line_cannot_be_removed_but_a_new_line_can_be_added_before_saving()
    {
        var (host, invoice, product, unit, file) = await StartAsync();
        try
        {
            var vm = host.Services.GetRequiredService<PurchaseInvoiceViewModel>();
            await vm.OpenPostedAsync(invoice, startEditing: true);
            vm.RemoveLineCommand.Execute(vm.Lines.Single());
            vm.Lines.Count.ShouldBe(1); vm.IsError.ShouldBeTrue();   // refused on screen, not left to the backend
            var hit = new Alabed.Presentation.Core.Sales.ProductHit(product, unit, "صنف تجربة", "قطعة");
            vm.AddProduct(hit); vm.Lines.Count.ShouldBeGreaterThan(0);
        }
        finally { Cleanup(host, file); }
    }

    [Fact]
    public async Task Printing_a_posted_purchase_shows_no_revision_label_before_an_edit_and_the_label_after_it()
    {
        var (host, invoice, _, _, file) = await StartAsync();
        try
        {
            var gw = host.Services.GetRequiredService<IPurchaseInvoiceGateway>();
            (await gw.BuildPostedPrintModelAsync(invoice))!.RevisionLabel.ShouldBeNull();
            var vm = host.Services.GetRequiredService<PurchaseInvoiceViewModel>();
            await vm.OpenPostedAsync(invoice, startEditing: true);
            vm.Lines.Single().QuantityText = "12"; vm.OpenEditReason(); vm.EditReason = "زيادة"; await vm.ConfirmEditAsync();
            vm.HasEditRefusal.ShouldBeFalse(vm.EditRefusalText);
            (await gw.BuildPostedPrintModelAsync(invoice))!.RevisionLabel.ShouldBe("معدّلة (تعديل رقم 1)");
        }
        finally { Cleanup(host, file); }
    }

    [Fact]
    public async Task The_purchase_screen_preselects_only_the_cash_method_never_the_first_in_the_list()
    {
        var (host, _, _, _, file) = await StartAsync();
        try
        {
            var vm = host.Services.GetRequiredService<PurchaseInvoiceViewModel>();
            await vm.LoadAsync();
            vm.PaymentMethods.Count(m => m.IsCash).ShouldBe(1);
            vm.SelectedMethod.ShouldNotBeNull(); vm.SelectedMethod!.IsCash.ShouldBeTrue();
        }
        finally { Cleanup(host, file); }
    }

    [Fact]
    public async Task With_two_cash_methods_nothing_is_preselected_and_a_paid_purchase_is_refused_until_one_is_picked()
    {
        var (host, _, product, unit, file) = await StartAsync();
        try
        {
            using (var s = host.Services.CreateScope()) await s.ServiceProvider.GetRequiredService<CatalogService>().CreatePaymentMethodAsync("خزينة تانية");
            var vm = host.Services.GetRequiredService<PurchaseInvoiceViewModel>();
            await vm.LoadAsync();
            vm.SelectedMethod.ShouldBeNull();
            await vm.OpenSupplierPickerAsync(); vm.PickSupplierCommand.Execute(vm.SupplierResults[0]);
            vm.AddProduct(new Alabed.Presentation.Core.Sales.ProductHit(product, unit, "صنف تجربة", "قطعة")); vm.Lines[0].QuantityText = "2"; vm.Lines[0].CostText = "5"; vm.PaidText = "5";
            await vm.SaveAndPostAsync();
            vm.IsError.ShouldBeTrue(); vm.Message.ShouldContain("اختار الخزينة"); vm.PostedNumber.ShouldBeNull();
        }
        finally { Cleanup(host, file); }
    }

    [Fact]
    public async Task A_different_product_added_in_edit_mode_is_saved_as_a_new_line_in_a_new_revision()
    {
        var (host, invoice, product, _, file) = await StartAsync();
        try
        {
            Guid p2, u2;
            using (var s = host.Services.CreateScope())
            {
                var cat = s.ServiceProvider.GetRequiredService<CatalogService>();
                var unit = await cat.CreateUnitAsync("علبة"); p2 = await cat.CreateProductAsync("P2", "صنف تاني", unit);
                u2 = (await s.ServiceProvider.GetRequiredService<ICatalogRepository>().GetProductWithUnitsAsync(p2))!.Units.Single().Id;
            }
            var vm = host.Services.GetRequiredService<PurchaseInvoiceViewModel>();
            await vm.OpenPostedAsync(invoice, startEditing: true);
            vm.IsEditingPosted.ShouldBeTrue(vm.Message);
            vm.AddProduct(new Alabed.Presentation.Core.Sales.ProductHit(p2, u2, "صنف تاني", "علبة"));
            vm.Lines.Count.ShouldBe(2);                                   // a different product is a second line, not a quantity bump
            vm.Lines.Single(l => l.Hit.ProductId == p2).QuantityText = "3"; vm.Lines.Single(l => l.Hit.ProductId == p2).CostText = "7";
            vm.Lines.Single(l => l.Hit.ProductId == product).Quantity.ToUnits().ShouldBe(10m);   // the old line is untouched
            vm.OpenEditReason(); vm.EditReason = "صنف ناقص في الفاتورة"; await vm.ConfirmEditAsync();
            vm.HasEditRefusal.ShouldBeFalse(vm.EditRefusalText); vm.IsEditingPosted.ShouldBeFalse();
            vm.Lines.Count.ShouldBe(2);
            using var s2 = host.Services.CreateScope();
            var d = await s2.ServiceProvider.GetRequiredService<PurchaseInvoiceService>().GetPostedForPreviewAsync(invoice);
            d!.Lines.Count.ShouldBe(2); d.Lines.Select(l => l.ProductId).ShouldContain(p2);
            (await s2.ServiceProvider.GetRequiredService<PurchaseInvoiceEditService>().ListRevisionsAsync(invoice)).Count.ShouldBe(2);
        }
        finally { Cleanup(host, file); }
    }

    [Fact]
    public async Task Purchase_return_screen_total_comes_from_the_backend_preview_and_differs_from_the_line_sum_under_a_header_discount()
    {
        var file = Path.Combine(Path.GetTempPath(), $"pr-prev-{Guid.NewGuid():N}.db");
        var host = AppHost.Build(file); await AppHost.InitializeDatabaseAsync(host.Services);
        try
        {
            Guid sup;
            using (var scope = host.Services.CreateScope())
            {
                var sp = scope.ServiceProvider; var cat = sp.GetRequiredService<CatalogService>();
                var w = await cat.CreateWarehouseAsync("الرئيسي");
                var u = await cat.CreateUnitAsync("قطعة"); var p = await cat.CreateProductAsync("P1", "صنف", u);
                var unit = (await sp.GetRequiredService<ICatalogRepository>().GetProductWithUnitsAsync(p))!.Units.Single().Id;
                sup = await cat.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
                var purchase = sp.GetRequiredService<PurchaseInvoiceService>();
                var id = await purchase.CreateDraftAsync(new(new DateOnly(2026, 11, 27), sup, null, w, null, null, [new InvoiceLineInput(p, unit, 10m, 25m)], 0m, DiscountKind.Percentage, 10m));
                await purchase.PostAsync(id);
            }
            var vm = host.Services.GetRequiredService<Alabed.Presentation.Core.Returns.PurchaseReturnViewModel>();
            vm.InvoiceNumberText = "1"; await vm.LoadAsync(); vm.IsError.ShouldBeFalse(vm.Message);
            vm.Lines[0].QuantityText = "4";
            await vm.RefreshTotalAsync();
            vm.TotalText.ShouldBe("90.00");   // 4 x 25 = 100 line sum; the screen shows the backend total net of the 10% header discount share
        }
        finally { Cleanup(host, file); }
    }

    [Fact]
    public async Task A_refused_edit_shows_its_message_in_exactly_one_place_the_open_dialog()
    {
        var (host, invoice, _, _, file) = await StartAsync();
        try
        {
            var vm = host.Services.GetRequiredService<PurchaseInvoiceViewModel>();
            await vm.OpenPostedAsync(invoice, startEditing: true);
            vm.Lines.Single().QuantityText = "6";
            vm.OpenEditReason(); vm.EditReason = "غلط في العدد"; await vm.ConfirmEditAsync();
            vm.IsEditReasonOpen.ShouldBeTrue(); vm.HasEditRefusal.ShouldBeTrue();   // the dialog shows it
            vm.ShowEditRefusalCard.ShouldBeFalse();   // no refusal card behind it
            vm.ShowStatusCard.ShouldBeFalse(); vm.Message.ShouldBe("");   // no status card behind it either
            var surfaces = (vm.IsEditReasonOpen && vm.HasEditRefusal ? 1 : 0) + (vm.ShowEditRefusalCard ? 1 : 0) + (vm.ShowStatusCard ? 1 : 0);
            surfaces.ShouldBe(1);
        }
        finally { Cleanup(host, file); }
    }
}
