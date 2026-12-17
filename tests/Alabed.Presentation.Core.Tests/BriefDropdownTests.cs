using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.Purchases;
using Alabed.Presentation.Core.Sales;
using Alabed.Printing;
using Shouldly;
using Xunit;

/// <summary>Party-history dropdown (39725774/39728506): button opens it, Up/Down moves the highlight,
/// Enter opens the highlighted invoice in the read-only preview, and the party balance shows مدين/دائن.</summary>
public class BriefDropdownTests
{
    sealed class FakeInvoicePrinter : IInvoicePrinter
    {
        public InvoicePrintModel? Previewed;
        public void Preview(InvoicePrintModel model) => Previewed = model;
        public void PrintSilent(InvoicePrintModel model) { }
    }

    static async Task<(IHost host, string file, ProductHit hit, Guid customer, Guid supplier)> Seed()
    {
        var file = Path.Combine(Path.GetTempPath(), $"alabed-{Guid.NewGuid():N}.db");
        var host = AppHost.Build(file);
        await AppHost.InitializeDatabaseAsync(host.Services);
        Guid p1, customer, supplier;
        using (var s = host.Services.CreateScope())
        {
            var cat = s.ServiceProvider.GetRequiredService<CatalogService>();
            var unit = await cat.CreateUnitAsync("قطعة");
            await cat.CreateWarehouseAsync("الرئيسي");
            p1 = await cat.CreateProductAsync("P1", "بلية", unit);
            customer = await cat.CreatePartyAsync("C1", "عميل اختبار", PartyType.Customer);
            supplier = await cat.CreatePartyAsync("S1", "مورد اختبار", PartyType.Supplier);
            await TestSeed.SeedStockAsync(host.Services, p1, 1000);
        }
        var repo = host.Services.CreateScope().ServiceProvider.GetRequiredService<Alabed.Application.Abstractions.ICatalogRepository>();
        var u1 = (await repo.GetProductWithUnitsAsync(p1))!.Units.First().Id;
        return (host, file, new ProductHit(p1, u1, "بلية", "قطعة"), customer, supplier);
    }

    static void Clean(string file) { foreach (var f in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(file) + "*")) try { File.Delete(f); } catch { } }

    [Fact]
    public async Task Sales_dropdown_opens_with_the_first_row_highlighted_and_enter_opens_it()
    {
        var (host, file, hit, customer, _) = await Seed();
        try
        {
            var vm = host.Services.GetRequiredService<SalesInvoiceViewModel>();
            vm.Printer = new FakeInvoicePrinter();
            vm.CustomerId = customer;
            vm.Lines.Add(new SalesLineViewModel(hit, [hit], Quantity.FromUnits(1), Money.FromPiastres(5000)));
            vm.ReceivedText = "0";
            await vm.SaveAndPostAsync();
            vm.PostedNumber.ShouldNotBeNull();
            vm.NewInvoice();

            vm.CustomerId = customer;
            await vm.RefreshCustomerBriefAsync();
            vm.CustomerBriefItems.Count.ShouldBe(1);

            vm.ToggleBriefCommand.Execute(null);
            vm.IsBriefOpen.ShouldBeTrue();
            vm.BriefHighlight.ShouldBe(0);
            vm.MoveBriefHighlight(1);                       // clamps at the last row
            vm.BriefHighlight.ShouldBe(0);

            await vm.OpenHighlightedBriefAsync();
            vm.IsBriefOpen.ShouldBeFalse();                 // Enter closes the dropdown
            ((FakeInvoicePrinter)vm.Printer).Previewed.ShouldNotBeNull();   // and opens the read-only preview
            vm.HasBalance.ShouldBeTrue();                   // the balance line is there for the dropdown
            vm.BalanceText.ShouldContain("عليه");           // he owes us the unpaid invoice
        }
        finally { host.Dispose(); Clean(file); }
    }

    [Fact]
    public async Task Sales_dropdown_without_a_customer_says_so_and_shows_nothing()
    {
        var (host, file, _, _, _) = await Seed();
        try
        {
            var vm = host.Services.GetRequiredService<SalesInvoiceViewModel>();
            vm.ToggleBriefCommand.Execute(null);
            vm.IsBriefOpen.ShouldBeTrue();
            vm.BriefHighlight.ShouldBe(-1);
            vm.StatusMessage.ShouldContain("اختار عميل الأول");
            await vm.OpenHighlightedBriefAsync();           // nothing highlighted: no crash, no preview
        }
        finally { host.Dispose(); Clean(file); }
    }

    [Fact]
    public async Task Purchase_dropdown_shows_the_supplier_balance_and_enter_opens_the_invoice()
    {
        var (host, file, hit, _, supplier) = await Seed();
        try
        {
            var vm = host.Services.GetRequiredService<PurchaseInvoiceViewModel>();
            await vm.LoadAsync();
            vm.Printer = new FakeInvoicePrinter();
            vm.SupplierId = supplier;
            await vm.RefreshSupplierBalanceAsync();
            vm.BalanceText.ShouldBe("متصفر");               // no transactions yet: a clear zero state
            vm.HasBalance.ShouldBeTrue();
            vm.AddProduct(hit);
            vm.Lines[0].CostText = "40";
            await vm.SaveAndPostAsync();                    // unpaid: we owe him
            vm.PostedNumber.ShouldNotBeNull();
            vm.NewInvoice();

            vm.SupplierId = supplier;
            await vm.RefreshSupplierBriefAsync();
            await vm.RefreshSupplierBalanceAsync();
            vm.SupplierBriefItems.Count.ShouldBe(1);
            vm.HasBalance.ShouldBeTrue();
            vm.BalanceText.ShouldContain("ليه");            // credit side: money we owe the supplier
            vm.BalanceText.ShouldContain("علينا");

            vm.ToggleBriefCommand.Execute(null);
            vm.IsBriefOpen.ShouldBeTrue();
            vm.BriefHighlight.ShouldBe(0);
            await vm.OpenHighlightedBriefAsync();
            vm.IsBriefOpen.ShouldBeFalse();
            ((FakeInvoicePrinter)vm.Printer).Previewed.ShouldNotBeNull();
        }
        finally { host.Dispose(); Clean(file); }
    }
}
