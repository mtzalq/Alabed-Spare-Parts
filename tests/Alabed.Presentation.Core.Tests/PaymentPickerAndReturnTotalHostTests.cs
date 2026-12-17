using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Alabed.Infrastructure.Persistence;
using Alabed.Presentation.Core.Returns;
using Alabed.Presentation.Core.Sales;
using Shouldly;
using Xunit;

/// <summary>Real-host (SQLite, production gateway) tests: the sales payment-method picker feeds PostSalesOptions.PaymentMethodId, and the return screen shows the backend's total (net of the header discount).</summary>
public class PaymentPickerAndReturnTotalHostTests
{
    private static async Task<(Microsoft.Extensions.Hosting.IHost Host, SalesInvoiceViewModel Vm, ProductHit Hit, Guid Customer, Guid Bank, Guid? Cash, string File)> StartAsync(bool withCashMethod)
    {
        var file = Path.Combine(Path.GetTempPath(), $"pay-pick-{Guid.NewGuid():N}.db");
        var host = AppHost.Build(file); await AppHost.InitializeDatabaseAsync(host.Services);
        Guid product, unit, customer, bank; Guid? cash = null;
        using (var scope = host.Services.CreateScope())
        {
            var cat = scope.ServiceProvider.GetRequiredService<CatalogService>();
            await cat.CreateWarehouseAsync("الرئيسي");
            var u = await cat.CreateUnitAsync("قطعة"); product = await cat.CreateProductAsync("P1", "صنف", u);
            unit = (await scope.ServiceProvider.GetRequiredService<ICatalogRepository>().GetProductWithUnitsAsync(product))!.Units.Single().Id;
            customer = await cat.CreatePartyAsync("C1", "عميل", PartyType.Customer);
            // "بنك" sorts before "نقدي": a first-in-list pick would land on the bank
            bank = await cat.CreatePaymentMethodAsync("بنك", isCash: false);
            // the host seeds one «نقدي» cash method at init; the no-cash case deactivates it and adds a second non-cash method
            var ctx = scope.ServiceProvider.GetRequiredService<AlabedDbContext>();
            var seeded = await ctx.PaymentMethods.SingleAsync(m => m.IsCash);
            if (withCashMethod) cash = seeded.Id;
            else { seeded.Deactivate(); await ctx.SaveChangesAsync(); await cat.CreatePaymentMethodAsync("محفظة", isCash: false); }
        }
        await TestSeed.SeedStockAsync(host.Services, product, 100);
        var vm = host.Services.GetRequiredService<SalesInvoiceViewModel>();
        var hit = new ProductHit(product, unit, "صنف", "قطعة");
        return (host, vm, hit, customer, bank, cash, file);
    }

    private static void Cleanup(Microsoft.Extensions.Hosting.IHost host, string file) { host.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); foreach (var x in new[] { file, file + "-wal", file + "-shm" }) if (File.Exists(x)) File.Delete(x); }

    private static async Task<List<Guid>> ReceiptMethodsAsync(IServiceProvider sp)
    {
        using var s = sp.CreateScope();
        return await s.ServiceProvider.GetRequiredService<AlabedDbContext>().PartyPayments.AsNoTracking().Select(p => p.PaymentMethodId).ToListAsync();
    }

    [Fact]
    public async Task Picker_preselects_the_cash_method_not_the_first_in_the_list_and_posts_with_it()
    {
        var (host, vm, hit, customer, bank, cash, file) = await StartAsync(true);
        try
        {
            await vm.LoadPaymentMethodsAsync();
            vm.PaymentMethods.Count.ShouldBe(2);
            vm.SelectedMethod.ShouldNotBeNull(); vm.SelectedMethod!.Id.ShouldBe(cash!.Value); vm.SelectedMethod.IsCash.ShouldBeTrue();
            vm.CustomerId = customer;
            vm.Lines.Add(new SalesLineViewModel(hit, [hit], Quantity.FromUnits(2), Money.FromPiastres(5000)));
            vm.ShowMethodPicker.ShouldBeFalse();   // nothing received yet
            vm.ReceivedText = vm.TotalText; vm.ShowMethodPicker.ShouldBeTrue();
            await vm.SaveAndPostAsync();
            vm.IsError.ShouldBeFalse(vm.StatusMessage);
            (await ReceiptMethodsAsync(host.Services)).ShouldBe([cash.Value]);
        }
        finally { Cleanup(host, file); }
    }

    [Fact]
    public async Task A_method_the_cashier_picks_is_the_one_the_receipt_is_recorded_on()
    {
        var (host, vm, hit, customer, bank, cash, file) = await StartAsync(true);
        try
        {
            await vm.LoadPaymentMethodsAsync();
            vm.SelectedMethod = vm.PaymentMethods.Single(m => m.Id == bank);
            vm.CustomerId = customer;
            vm.Lines.Add(new SalesLineViewModel(hit, [hit], Quantity.FromUnits(1), Money.FromPiastres(5000)));
            vm.ReceivedText = vm.TotalText;
            await vm.SaveAndPostAsync();
            vm.IsError.ShouldBeFalse(vm.StatusMessage);
            (await ReceiptMethodsAsync(host.Services)).ShouldBe([bank]);
        }
        finally { Cleanup(host, file); }
    }

    [Fact]
    public async Task With_no_cash_method_nothing_is_preselected_and_posting_with_money_asks_for_a_pick_and_posts_nothing()
    {
        var (host, vm, hit, customer, bank, cash, file) = await StartAsync(false);
        try
        {
            await vm.LoadPaymentMethodsAsync();
            vm.SelectedMethod.ShouldBeNull();   // no first-in-list guess
            vm.CustomerId = customer;
            vm.Lines.Add(new SalesLineViewModel(hit, [hit], Quantity.FromUnits(1), Money.FromPiastres(5000)));
            vm.ReceivedText = vm.TotalText;
            await vm.SaveAndPostAsync();
            vm.IsError.ShouldBeTrue(); vm.StatusMessage.ShouldContain("اختار الخزينة"); vm.PostedNumber.ShouldBeNull();
            (await ReceiptMethodsAsync(host.Services)).ShouldBeEmpty();
            vm.SelectedMethod = vm.PaymentMethods.First(m => m.Id == bank);
            await vm.SaveAndPostAsync();
            vm.IsError.ShouldBeFalse(vm.StatusMessage); (await ReceiptMethodsAsync(host.Services)).ShouldBe([bank]);
        }
        finally { Cleanup(host, file); }
    }

    [Fact]
    public async Task Zero_received_needs_no_method_and_records_no_receipt()
    {
        var (host, vm, hit, customer, bank, cash, file) = await StartAsync(false);
        try
        {
            vm.CustomerId = customer;
            vm.Lines.Add(new SalesLineViewModel(hit, [hit], Quantity.FromUnits(1), Money.FromPiastres(5000)));
            vm.ReceivedText = "0";
            await vm.SaveAndPostAsync();
            vm.IsError.ShouldBeFalse(vm.StatusMessage); vm.PostedNumber.ShouldNotBeNull();
            (await ReceiptMethodsAsync(host.Services)).ShouldBeEmpty();
        }
        finally { Cleanup(host, file); }
    }

    [Fact]
    public async Task Return_screen_total_is_the_backend_total_net_of_the_header_discount_and_matches_what_posts()
    {
        var file = Path.Combine(Path.GetTempPath(), $"ret-total-{Guid.NewGuid():N}.db");
        var host = AppHost.Build(file); await AppHost.InitializeDatabaseAsync(host.Services);
        try
        {
            Guid customer;
            using (var s = host.Services.CreateScope())
            {
                var cat = s.ServiceProvider.GetRequiredService<CatalogService>();
                var unit = await cat.CreateUnitAsync("قطعة"); var wh = await cat.CreateWarehouseAsync("الرئيسي");
                customer = await cat.CreatePartyAsync("C9", "ورشة الأمل", PartyType.Customer);
                var p = await cat.CreateProductAsync("P9", "بلية", unit);
                var pu = (await s.ServiceProvider.GetRequiredService<ICatalogRepository>().GetProductWithUnitsAsync(p))!.Units.First().Id;
                await TestSeed.SeedStockAsync(host.Services, p, 10);
                var sales = s.ServiceProvider.GetRequiredService<SalesInvoiceService>();
                var id = await sales.CreateDraftAsync(new CreateSalesInvoiceInput(new DateOnly(2026, 11, 27), customer, null, wh, null, null, [new InvoiceLineInput(p, pu, 10m, 25m)], DiscountKind.Percentage, 10m));
                (await sales.PostAsync(id, new PostSalesOptions(AllowCreditRemainder: true))).Number.ShouldBe("1");
            }
            var vm = host.Services.GetRequiredService<SalesReturnViewModel>();
            vm.InvoiceNumberText = "1"; await vm.LoadAsync();
            vm.Lines[0].QuantityText = "4";
            await vm.RefreshTotalAsync();
            vm.TotalText.ShouldBe("90.00");   // 4 x 25 = 100, less the 10% header discount share; not the plain 100.00
            vm.Reason = "عيب مصنعي";
            await vm.PostAsync();
            vm.IsError.ShouldBeFalse(vm.Message); vm.Message.ShouldContain("90.00");
            using var s2 = host.Services.CreateScope();
            (await s2.ServiceProvider.GetRequiredService<PartyLedgerService>().GetBalanceAsync(customer)).Piastres.ShouldBe(13500);   // 225 - 90
        }
        finally { Cleanup(host, file); }
    }

    [Fact]
    public async Task Return_line_values_add_up_to_the_preview_under_a_header_discount()
    {
        var file = Path.Combine(Path.GetTempPath(), $"ret-lines-{Guid.NewGuid():N}.db");
        var host = AppHost.Build(file); await AppHost.InitializeDatabaseAsync(host.Services);
        try
        {
            using (var s = host.Services.CreateScope())
            {
                var cat = s.ServiceProvider.GetRequiredService<CatalogService>();
                var unit = await cat.CreateUnitAsync("قطعة"); var wh = await cat.CreateWarehouseAsync("الرئيسي");
                var customer = await cat.CreatePartyAsync("C9", "ورشة الأمل", PartyType.Customer);
                var p = await cat.CreateProductAsync("P9", "بلية", unit); var p2 = await cat.CreateProductAsync("P8", "زرار", unit);
                var repo = s.ServiceProvider.GetRequiredService<ICatalogRepository>();
                var pu = (await repo.GetProductWithUnitsAsync(p))!.Units.First().Id; var pu2 = (await repo.GetProductWithUnitsAsync(p2))!.Units.First().Id;
                await TestSeed.SeedStockAsync(host.Services, p, 10); await TestSeed.SeedStockAsync(host.Services, p2, 10);
                var sales = s.ServiceProvider.GetRequiredService<SalesInvoiceService>();
                var id = await sales.CreateDraftAsync(new CreateSalesInvoiceInput(new DateOnly(2026, 11, 27), customer, null, wh, null, null, [new InvoiceLineInput(p, pu, 10m, 25m), new InvoiceLineInput(p2, pu2, 10m, 7m)], DiscountKind.Percentage, 10m));
                await sales.PostAsync(id, new PostSalesOptions(AllowCreditRemainder: true));
            }
            var vm = host.Services.GetRequiredService<SalesReturnViewModel>();
            vm.InvoiceNumberText = "1"; await vm.LoadAsync();
            vm.Lines[0].QuantityText = "4"; vm.Lines[1].QuantityText = "3";
            await vm.RefreshTotalAsync();
            vm.TotalPending.ShouldBeFalse(); vm.TotalNote.ShouldBe("");
            vm.Lines[0].LineTotalText.ShouldBe("90.00"); vm.Lines[1].LineTotalText.ShouldBe("18.90");   // each line less its share of the 10% header discount
            var sum = vm.Lines.Sum(l => l.NetValue!.Value.Piastres);
            Fmt.Money(Alabed.Domain.Common.Money.FromPiastres(sum)).ShouldBe(vm.TotalText);   // the column adds up to the single total
            vm.TotalText.ShouldBe("108.90");
        }
        finally { Cleanup(host, file); }
    }
}
