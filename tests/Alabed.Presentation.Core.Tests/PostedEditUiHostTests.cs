using Microsoft.Extensions.DependencyInjection;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.History;
using Alabed.Presentation.Core.Sales;
using Shouldly;
using Xunit;

/// <summary>Real-host (SQLite, production gateway) tests for the posted-invoice edit screen: edit mode, reason, refusal card, stale revision, revision panel.</summary>
public class PostedEditUiHostTests
{
    private sealed record Seed(IServiceProvider Sp, Guid Invoice, Guid Product, Guid Unit);

    private static async Task<(IDisposable Host, Seed S, string File)> StartAsync(decimal bought = 10m, decimal sold = 4m)
    {
        var file = Path.Combine(Path.GetTempPath(), $"pe-ui-{Guid.NewGuid():N}.db");
        var host = AppHost.Build(file); await AppHost.InitializeDatabaseAsync(host.Services);
        Guid product, unit, invoice;
        using (var scope = host.Services.CreateScope())
        {
            var sp = scope.ServiceProvider; var cat = sp.GetRequiredService<CatalogService>();
            var w = await cat.CreateWarehouseAsync("الرئيسي");
            var u = await cat.CreateUnitAsync("قطعة"); product = await cat.CreateProductAsync("P1", "صنف تجربة", u);
            unit = (await sp.GetRequiredService<ICatalogRepository>().GetProductWithUnitsAsync(product))!.Units.Single().Id;
            var supplier = await cat.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            var purchase = sp.GetRequiredService<PurchaseInvoiceService>();
            var pi = await purchase.CreateDraftAsync(new(today, supplier, null, w, null, null, [new InvoiceLineInput(product, unit, bought, 10m)])); await purchase.PostAsync(pi);
            var cash = await cat.GetOrCreateCashCustomerAsync();
            var sales = sp.GetRequiredService<SalesInvoiceService>();
            invoice = await sales.CreateDraftAsync(new(today, cash, null, w, null, null, [new InvoiceLineInput(product, unit, sold, 20m)]));
            await sales.PostAsync(invoice, new PostSalesOptions());
        }
        return (host, new Seed(host.Services, invoice, product, unit), file);
    }

    private static void Cleanup(IDisposable host, string file) { host.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); File.Delete(file); }

    [Fact]
    public async Task Edit_with_reason_writes_revision_shows_it_in_the_panel_and_keeps_the_number()
    {
        var (host, s, file) = await StartAsync();
        try
        {
            var vm = s.Sp.GetRequiredService<SalesInvoiceViewModel>();
            await vm.OpenPostedAsync(s.Invoice, startEditing: false);
            vm.LinesEditable.ShouldBeFalse(); vm.CanShowEditButton.ShouldBeTrue(); vm.EditAllowed.ShouldBeTrue();   // gated by the real CanEdit call
            var number = vm.PostedNumber;
            await vm.BeginEditAsync();
            vm.IsEditingPosted.ShouldBeTrue(); vm.LinesEditable.ShouldBeTrue(); vm.HasEditBanner.ShouldBeTrue();
            vm.Lines.Single().QuantityText = "6";
            vm.OpenEditReason();
            vm.IsEditReasonOpen.ShouldBeTrue(); vm.CanConfirmEdit.ShouldBeFalse();   // reason is mandatory
            vm.EditReason = "العميل زوّد الكمية";
            await vm.ConfirmEditAsync();
            vm.HasEditRefusal.ShouldBeFalse(vm.EditRefusalText);
            vm.IsEditingPosted.ShouldBeFalse(); vm.PostedNumber.ShouldBe(number);
            vm.StatusMessage.ShouldContain("تعديل رقم 1");
            vm.Lines.Single().Quantity.ToUnits().ShouldBe(6m);
            vm.Revisions.HasRevisions.ShouldBeTrue(); vm.Revisions.Items.Count.ShouldBe(2);
            vm.Revisions.Items[1].Reason.ShouldBe("العميل زوّد الكمية");
            await Task.Delay(300);
            vm.Revisions.Diff.ShouldNotBeNull(); vm.Revisions.Diff!.ChangedLines.Count.ShouldBe(1);
        }
        finally { Cleanup(host, file); }
    }

    [Fact]
    public async Task Empty_reason_is_refused_and_nothing_is_written()
    {
        var (host, s, file) = await StartAsync();
        try
        {
            var vm = s.Sp.GetRequiredService<SalesInvoiceViewModel>();
            await vm.OpenPostedAsync(s.Invoice, startEditing: true);
            vm.Lines.Single().QuantityText = "5"; vm.OpenEditReason(); vm.EditReason = "   ";
            await vm.ConfirmEditAsync();
            vm.HasEditRefusal.ShouldBeTrue(); vm.IsEditingPosted.ShouldBeTrue();
            (await s.Sp.GetRequiredService<ISalesInvoiceGateway>().ListRevisionsAsync(s.Invoice)).Count.ShouldBe(1);
        }
        finally { Cleanup(host, file); }
    }

    [Fact]
    public async Task Edit_that_would_make_stock_negative_shows_the_backend_refusal_and_writes_nothing()
    {
        var (host, s, file) = await StartAsync();
        try
        {
            var vm = s.Sp.GetRequiredService<SalesInvoiceViewModel>();
            await vm.OpenPostedAsync(s.Invoice, startEditing: true);
            var line = vm.Lines.Single(); line.Quantity = Quantity.FromUnits(50m);   // bypass the line stock hint: the save itself must still refuse
            vm.OpenEditReason(); vm.EditReason = "اختبار";
            await vm.ConfirmEditAsync();
            vm.HasEditRefusal.ShouldBeTrue(); vm.EditRefusalText.Length.ShouldBeGreaterThan(5); vm.IsError.ShouldBeTrue();
            vm.IsEditingPosted.ShouldBeTrue();
            (await s.Sp.GetRequiredService<ISalesInvoiceGateway>().ListRevisionsAsync(s.Invoice)).Count.ShouldBe(1);
        }
        finally { Cleanup(host, file); }
    }

    [Fact]
    public async Task Voided_invoice_cannot_be_edited_button_is_off_and_edit_mode_refuses()
    {
        var (host, s, file) = await StartAsync();
        try
        {
            using (var scope = s.Sp.CreateScope()) await scope.ServiceProvider.GetRequiredService<SalesInvoiceService>().VoidAsync(s.Invoice, "إلغاء");
            var vm = s.Sp.GetRequiredService<SalesInvoiceViewModel>();
            await vm.OpenPostedAsync(s.Invoice, startEditing: true);
            vm.IsEditingPosted.ShouldBeFalse(); vm.EditAllowed.ShouldBeFalse();
            vm.HasEditRefusal.ShouldBeTrue(); vm.EditRefusalText.Length.ShouldBeGreaterThan(3);
        }
        finally { Cleanup(host, file); }
    }

    [Fact]
    public async Task Stale_revision_reloads_instead_of_overwriting_a_newer_edit()
    {
        var (host, s, file) = await StartAsync();
        try
        {
            var vm = s.Sp.GetRequiredService<SalesInvoiceViewModel>();
            await vm.OpenPostedAsync(s.Invoice, startEditing: true);
            vm.Lines.Single().QuantityText = "5"; vm.OpenEditReason(); vm.EditReason = "من الشاشة";
            // somebody else saves revision 1 first
            var gw = s.Sp.GetRequiredService<ISalesInvoiceGateway>();
            var d = await gw.LoadPostedForEditAsync(s.Invoice);
            var other = new EditPostedSalesInput(d.Detail.Date, d.Detail.Time, d.CashCustomerId, null, null, null,
                [new EditPostedLineInput(d.LineIds[0], s.Product, s.Unit, 4m, 25m)]);
            (await gw.EditPostedAsync(s.Invoice, other, "من مكان تاني", d.Revision)).Succeeded.ShouldBeTrue();
            await vm.ConfirmEditAsync();
            (await gw.ListRevisionsAsync(s.Invoice)).Count.ShouldBe(2);   // ours was not written over theirs
            vm.IsError.ShouldBeTrue(); vm.HasEditRefusal.ShouldBeTrue();
            vm.Lines.Single().Price.Piastres.ShouldBe(2500);              // screen now shows what is stored
        }
        finally { Cleanup(host, file); }
    }

    [Fact]
    public async Task History_edit_button_runs_the_real_CanEdit_check_before_opening()
    {
        var (host, s, file) = await StartAsync();
        try
        {
            Guid? opened = null;
            var hist = new InvoiceHistoryViewModel(InvoiceHistoryKind.Sales, s.Sp.GetRequiredService<IInvoiceHistoryGateway>(), clock: () => DateTime.UtcNow) { OpenEdit = id => { opened = id; return Task.CompletedTask; } };
            await hist.LoadAsync();
            var row = hist.Rows.Single(); hist.CanOfferEdit.ShouldBeTrue();
            await hist.EditInvoiceCommand.ExecuteAsync(row);
            opened.ShouldBe(s.Invoice);
            using (var scope = s.Sp.CreateScope()) await scope.ServiceProvider.GetRequiredService<SalesInvoiceService>().VoidAsync(s.Invoice, "إلغاء");
            opened = null; await hist.RefreshAsync();
            await hist.EditInvoiceCommand.ExecuteAsync(hist.Rows.Single());
            opened.ShouldBeNull(); hist.IsError.ShouldBeTrue();
        }
        finally { Cleanup(host, file); }
    }

    [Fact]
    public async Task Escape_closes_the_reason_box_and_cancel_invoice_is_blocked_while_editing()
    {
        var (host, s, file) = await StartAsync();
        try
        {
            var vm = s.Sp.GetRequiredService<SalesInvoiceViewModel>();
            await vm.OpenPostedAsync(s.Invoice, startEditing: true);
            vm.Lines.Single().QuantityText = "5"; vm.OpenEditReason(); vm.IsEditReasonOpen.ShouldBeTrue();
            vm.HandleAction("cancel").ShouldBeTrue(); vm.IsEditReasonOpen.ShouldBeFalse(); vm.IsEditingPosted.ShouldBeTrue();
            vm.OpenVoidDialog(); vm.VoidDialog.ShouldBeNull(); vm.IsError.ShouldBeTrue();
        }
        finally { Cleanup(host, file); }
    }

    [Fact]
    public async Task Printing_a_posted_sale_shows_no_revision_label_before_an_edit_and_the_label_after_it()
    {
        var (host, s, file) = await StartAsync();
        try
        {
            var gw = s.Sp.GetRequiredService<ISalesInvoiceGateway>();
            (await gw.BuildPostedPrintModelAsync(s.Invoice))!.RevisionLabel.ShouldBeNull();
            var vm = s.Sp.GetRequiredService<SalesInvoiceViewModel>();
            await vm.OpenPostedAsync(s.Invoice, startEditing: true);
            vm.Lines.Single().QuantityText = "6"; vm.OpenEditReason(); vm.EditReason = "زيادة"; await vm.ConfirmEditAsync();
            vm.HasEditRefusal.ShouldBeFalse(vm.EditRefusalText);
            (await gw.BuildPostedPrintModelAsync(s.Invoice))!.RevisionLabel.ShouldBe("معدّلة (تعديل رقم 1)");
        }
        finally { Cleanup(host, file); }
    }
}
