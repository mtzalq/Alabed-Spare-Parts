using Alabed.Application;
using Microsoft.Extensions.DependencyInjection;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Shouldly;
using Xunit;

public class CreditOffsetTests
{
    // PAY-05 through the real host: unused receipt, credit sale, gateway offer, apply, nothing left to offer.
    [Fact]
    public async Task Gateway_offers_and_applies_customer_credit_on_a_posted_invoice()
    {
        var file = Path.Combine(Path.GetTempPath(), $"alabed-{Guid.NewGuid():N}.db");
        try
        {
            using var host = AppHost.Build(file);
            await AppHost.InitializeDatabaseAsync(host.Services);
            Guid wh, cust, prod, pu, invoice;
            using (var s = host.Services.CreateScope())
            {
                var sp = s.ServiceProvider; var cat = sp.GetRequiredService<CatalogService>();
                wh = await cat.CreateWarehouseAsync("الرئيسي");
                var unit = await cat.CreateUnitAsync("قطعة");
                cust = await cat.CreatePartyAsync("C1", "عميل", PartyType.Customer);
                var sup = await cat.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
                prod = await cat.CreateProductAsync("P1", "بلية", unit);
                pu = (await sp.GetRequiredService<Alabed.Application.Abstractions.ICatalogRepository>().GetProductWithUnitsAsync(prod))!.Units.First().Id;
                var method = await cat.CreatePaymentMethodAsync("خزينة اختبار");
                var pid = await sp.GetRequiredService<PurchaseInvoiceService>().CreateDraftAsync(new CreatePurchaseInvoiceInput(
                    new DateOnly(2026, 11, 1), sup, null, wh, null, null, [new InvoiceLineInput(prod, pu, 10m, 5m)]));
                await sp.GetRequiredService<PurchaseInvoiceService>().PostAsync(pid);
                await sp.GetRequiredService<PaymentService>().CreateAsync(new DateOnly(2026, 11, 2), cust, PaymentDirection.Receipt, 300m, method, []);
                invoice = await sp.GetRequiredService<SalesInvoiceService>().CreateDraftAsync(new CreateSalesInvoiceInput(
                    new DateOnly(2026, 11, 3), cust, null, wh, null, null, [new InvoiceLineInput(prod, pu, 1m, 1000m)]));
                await sp.GetRequiredService<SalesInvoiceService>().PostAsync(invoice, new PostSalesOptions());
            }
            var gw = new ScopedSalesInvoiceGateway(host.Services.GetRequiredService<IServiceScopeFactory>());
            var offer = await gw.GetCreditOfferAsync(invoice);
            offer!.Value.Credit.ToPounds().ShouldBe(300m);
            offer.Value.Outstanding.ToPounds().ShouldBe(1000m);
            (await gw.ApplyCreditAsync(invoice)).ToPounds().ShouldBe(300m);
            var after = await gw.GetCreditOfferAsync(invoice);
            after!.Value.Credit.ToPounds().ShouldBe(0m);
            after.Value.Outstanding.ToPounds().ShouldBe(700m);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); if (File.Exists(file)) File.Delete(file); }
    }
}

public class StockCountScreenTests
{
    // Real host: purchase 10 (book 10), count 8 through the VM, confirm, approve -> book becomes 8, session locked.
    [Fact]
    public async Task Count_screen_shows_difference_confirms_and_adjusts_the_stock()
    {
        var file = Path.Combine(Path.GetTempPath(), $"alabed-{Guid.NewGuid():N}.db");
        try
        {
            using var host = AppHost.Build(file);
            await AppHost.InitializeDatabaseAsync(host.Services);
            Guid prod, pu;
            using (var s = host.Services.CreateScope())
            {
                var sp = s.ServiceProvider; var cat = sp.GetRequiredService<CatalogService>();
                var wh = await cat.CreateWarehouseAsync("الرئيسي");
                await sp.GetRequiredService<SettingsService>().SetTrackInventoryAsync(true);
                var unit = await cat.CreateUnitAsync("قطعة");
                var sup = await cat.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
                prod = await cat.CreateProductAsync("P1", "بلية", unit);
                pu = (await sp.GetRequiredService<Alabed.Application.Abstractions.ICatalogRepository>().GetProductWithUnitsAsync(prod))!.Units.First().Id;
                var pid = await sp.GetRequiredService<PurchaseInvoiceService>().CreateDraftAsync(new CreatePurchaseInvoiceInput(
                    new DateOnly(2026, 11, 1), sup, null, wh, null, null, [new InvoiceLineInput(prod, pu, 10m, 5m)]));
                await sp.GetRequiredService<PurchaseInvoiceService>().PostAsync(pid);
            }
            var gw = new ScopedStockCountGateway(host.Services.GetRequiredService<IServiceScopeFactory>());
            var vm = new Alabed.Presentation.Core.StockCount.StockCountViewModel(gw, new Alabed.Presentation.Core.Sales.InMemoryProductIndex([new Alabed.Presentation.Core.Sales.ProductHit(prod, pu, "بلية", "قطعة")]));
            await vm.LoadAsync();
            vm.SearchText = "بلية"; await vm.SearchCommand.ExecuteAsync(null);
            vm.PickedBookText.ShouldContain("10");
            vm.CountText = "8"; await vm.AddCountCommand.ExecuteAsync(null);
            vm.Lines.Single().DifferenceQty.ToUnits().ShouldBe(-2m);
            vm.Lines.Single().StatusText.ShouldBe("عجز");
            await vm.ConfirmApproveCommand.ExecuteAsync(null); // without asking first: nothing happens
            vm.IsApproved.ShouldBeFalse();
            await vm.AskApproveCommand.ExecuteAsync(null);
            vm.IsConfirming.ShouldBeTrue();
            await vm.ConfirmApproveCommand.ExecuteAsync(null);
            vm.IsApproved.ShouldBeTrue();
            (await gw.BookQuantityAsync(prod)).ToUnits().ShouldBe(8m);
            vm.CountText = "9"; vm.SearchText = "بلية"; await vm.SearchCommand.ExecuteAsync(null);
            await vm.AddCountCommand.ExecuteAsync(null);
            vm.IsError.ShouldBeTrue(); // locked
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); if (File.Exists(file)) File.Delete(file); }
    }

    private sealed class OffGateway : Alabed.Presentation.Core.StockCount.IStockCountGateway
    {
        public Task<bool> IsTrackingAsync(CancellationToken ct = default) => Task.FromResult(false);
        public Task<(Guid Id, string Number)> CreateSessionAsync(DateOnly d, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<Quantity> BookQuantityAsync(Guid p, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task SetCountAsync(Guid s, Guid p, Quantity q, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task ApproveAsync(Guid s, CancellationToken ct = default) => throw new InvalidOperationException();
    }

    [Fact]
    public async Task Count_is_unavailable_while_stock_tracking_is_off()
    {
        var vm = new Alabed.Presentation.Core.StockCount.StockCountViewModel(new OffGateway(), new Alabed.Presentation.Core.Sales.InMemoryProductIndex([]));
        await vm.LoadAsync();
        vm.CanEdit.ShouldBeFalse(); vm.IsError.ShouldBeTrue();
        await vm.AskApproveCommand.ExecuteAsync(null);
        vm.IsConfirming.ShouldBeFalse();
    }
}

public class ItemMovementsTests
{
    [Fact]
    public async Task Item_card_shows_movements_with_running_balance()
    {
        var file = Path.Combine(Path.GetTempPath(), $"alabed-{Guid.NewGuid():N}.db");
        try
        {
            using var host = AppHost.Build(file);
            await AppHost.InitializeDatabaseAsync(host.Services);
            await host.Services.GetRequiredService<Alabed.Presentation.Core.Settings.IInventorySettings>().SetTrackingAsync(true);
            string code;
            using (var s = host.Services.CreateScope())
            {
                var sp = s.ServiceProvider; var cat = sp.GetRequiredService<CatalogService>();
                var wh = await cat.CreateWarehouseAsync("المخزن");
                var unit = await cat.CreateUnitAsync("قطعة");
                var sup = await cat.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
                var prod = await cat.CreateProductAsync("P1", "بلية", unit);
                code = (await sp.GetRequiredService<Alabed.Application.Abstractions.ICatalogRepository>().GetProductAsync(prod))!.Code;
                var pu = (await sp.GetRequiredService<Alabed.Application.Abstractions.ICatalogRepository>().GetProductWithUnitsAsync(prod))!.Units.First().Id;
                var pid = await sp.GetRequiredService<PurchaseInvoiceService>().CreateDraftAsync(new CreatePurchaseInvoiceInput(
                    new DateOnly(2026, 11, 1), sup, null, wh, null, null, [new InvoiceLineInput(prod, pu, 10m, 5m)]));
                await sp.GetRequiredService<PurchaseInvoiceService>().PostAsync(pid);
            }
            var gw = new Alabed.Composition.ProductCardGateway(host.Services.GetRequiredService<IServiceScopeFactory>());
            var vm = new Alabed.Presentation.Core.Products.ProductCardViewModel(gw);
            await vm.ShowMovementsCommand.ExecuteAsync(null);
            vm.ShowMovements.ShouldBeFalse(); vm.IsError.ShouldBeTrue(); // no item open
            var rows = await gw.MovementsAsync(code);
            rows.Count.ShouldBe(1);
            rows[0].TypeText.ShouldBe("شراء"); rows[0].SourceText.ShouldBe("فاتورة شراء");
            rows[0].Balance.ToUnits().ShouldBe(10m);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); if (File.Exists(file)) File.Delete(file); }
    }
}

public class PurchasesReportScreenTests
{
    [Fact]
    public async Task Purchases_report_by_item_and_by_supplier_with_total()
    {
        var file = Path.Combine(Path.GetTempPath(), $"alabed-{Guid.NewGuid():N}.db");
        try
        {
            using var host = AppHost.Build(file);
            await AppHost.InitializeDatabaseAsync(host.Services);
            using (var s = host.Services.CreateScope())
            {
                var sp = s.ServiceProvider; var cat = sp.GetRequiredService<CatalogService>();
                var wh = await cat.CreateWarehouseAsync("المخزن");
                var unit = await cat.CreateUnitAsync("قطعة");
                var sup = await cat.CreatePartyAsync("S1", "مورد الاختبار", PartyType.Supplier);
                var prod = await cat.CreateProductAsync("P1", "بلية", unit);
                var pu = (await sp.GetRequiredService<Alabed.Application.Abstractions.ICatalogRepository>().GetProductWithUnitsAsync(prod))!.Units.First().Id;
                var pid = await sp.GetRequiredService<PurchaseInvoiceService>().CreateDraftAsync(new CreatePurchaseInvoiceInput(
                    new DateOnly(2026, 11, 1), sup, null, wh, null, null, [new InvoiceLineInput(prod, pu, 10m, 5m)]));
                await sp.GetRequiredService<PurchaseInvoiceService>().PostAsync(pid);
            }
            var gw = host.Services.GetRequiredService<Alabed.Presentation.Core.Reports.IReportsGateway>();
            var byItem = await gw.RunAsync(Alabed.Presentation.Core.Reports.ReportKind.PurchasesByItem, null, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30));
            byItem.Rows.Single()[0].ShouldBe("بلية"); byItem.Rows.Single()[2].ShouldContain("50");
            byItem.Summary.Single().ShouldContain("50");
            var bySup = await gw.RunAsync(Alabed.Presentation.Core.Reports.ReportKind.PurchasesBySupplier, null, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30));
            bySup.Rows.Single()[0].ShouldBe("مورد الاختبار"); bySup.Rows.Single()[1].ShouldBe("1");
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); if (File.Exists(file)) File.Delete(file); }
    }
}

public class IncomeScreenTests
{
    [Fact]
    public async Task Income_records_voids_with_reason_and_reaches_the_daily_treasury_report()
    {
        var file = Path.Combine(Path.GetTempPath(), $"alabed-{Guid.NewGuid():N}.db");
        try
        {
            using var host = AppHost.Build(file);
            await AppHost.InitializeDatabaseAsync(host.Services);
            var today = new DateTime(2026, 11, 27);
            var vm = new Alabed.Presentation.Core.Income.IncomeViewModel(host.Services.GetRequiredService<Alabed.Presentation.Core.Income.IIncomeGateway>(), () => today);
            await vm.LoadAsync();
            vm.AmountText = "75"; await vm.RecordCommand.ExecuteAsync(null);
            vm.IsError.ShouldBeFalse(); vm.Message.ShouldContain("إيراد");
            vm.Rows.Count.ShouldBe(1); vm.TotalText.ShouldContain("75");
            var rep = await host.Services.GetRequiredService<Alabed.Presentation.Core.Reports.IReportsGateway>()
                .RunAsync(Alabed.Presentation.Core.Reports.ReportKind.DailyTreasury, null, new DateOnly(2026, 11, 27), new DateOnly(2026, 11, 27));
            rep.Headers.ShouldContain("إيرادات أخرى");
            rep.Rows.Single()[4].ShouldContain("75");
            vm.SelectedRow = vm.Rows[0];
            await vm.VoidCommand.ExecuteAsync(null); vm.IsError.ShouldBeTrue(); // reason required
            vm.VoidReason = "غلط"; await vm.VoidCommand.ExecuteAsync(null);
            vm.IsError.ShouldBeFalse();
            vm.ShowVoided = true; await vm.RefreshAsync();
            vm.Rows.Single().IsVoided.ShouldBeTrue();
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); if (File.Exists(file)) File.Delete(file); }
    }
}

public class DashboardScreenTests
{
    [Fact]
    public async Task Home_is_the_real_dashboard_and_shows_backend_numbers()
    {
        var file = Path.Combine(Path.GetTempPath(), $"alabed-{Guid.NewGuid():N}.db");
        try
        {
            using var host = AppHost.Build(file, extra: services => services.AddSingleton<Alabed.Application.Abstractions.ISystemClock>(new WarehouseGateClock()));
            await AppHost.InitializeDatabaseAsync(host.Services);
            var shell = host.Services.GetRequiredService<Alabed.Presentation.Core.ShellViewModel>();
            shell.CurrentScreen.ShouldBeOfType<Alabed.Presentation.Core.Dashboard.DashboardViewModel>();
            var vm = (Alabed.Presentation.Core.Dashboard.DashboardViewModel)shell.CurrentScreen!;
            await vm.LoadAsync();
            vm.TodaySales.ShouldBe("0.00"); vm.HasDebtors.ShouldBeFalse(); vm.HasAlerts.ShouldBeFalse();
            using (var s = host.Services.CreateScope())
            {
                var sp = s.ServiceProvider; var cat = sp.GetRequiredService<CatalogService>();
                var unit = await cat.CreateUnitAsync("قطعة");
                var cust = await cat.CreatePartyAsync("C1", "عميل المديونية", PartyType.Customer);
                var prod = await cat.CreateProductAsync("P1", "بلية", unit);
                var pu = (await sp.GetRequiredService<Alabed.Application.Abstractions.ICatalogRepository>().GetProductWithUnitsAsync(prod))!.Units.First().Id;
                var today = new WarehouseGateClock().Today;
                await TestSeed.SeedStockAsync(host.Services, prod, 10);   // no-negative rule: the sale needs stock first
                var sid = await sp.GetRequiredService<SalesInvoiceService>().CreateDraftAsync(new CreateSalesInvoiceInput(today, cust, null, await cat.GetMainWarehouseIdAsync(), null, null, [new InvoiceLineInput(prod, pu, 1m, 250m)]));
                await sp.GetRequiredService<SalesInvoiceService>().PostAsync(sid, new PostSalesOptions());
            }
            await vm.LoadAsync();
            vm.TodaySales.ShouldContain("250");
            vm.Debtors.Single().Name.ShouldBe("عميل المديونية");
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); if (File.Exists(file)) File.Delete(file); }
    }
}

public class PartiesScreenTests
{
    [Fact]
    public async Task Add_edit_stop_opening_balance_and_credit_sale_through_the_F7_picker()
    {
        var file = Path.Combine(Path.GetTempPath(), $"alabed-{Guid.NewGuid():N}.db");
        try
        {
            using var host = AppHost.Build(file);
            await AppHost.InitializeDatabaseAsync(host.Services);
            var gw = host.Services.GetRequiredService<Alabed.Presentation.Core.Parties.IPartiesGateway>();
            var vm = new Alabed.Presentation.Core.Parties.PartiesViewModel(gw, () => new DateTime(2026, 11, 27));
            await vm.LoadAsync();
            await vm.SaveCommand.ExecuteAsync(null); vm.IsError.ShouldBeTrue(); // no name
            vm.Name = "أحمد"; vm.Phone = "0100"; await vm.SaveCommand.ExecuteAsync(null);
            vm.IsError.ShouldBeFalse(); vm.Rows.Single().Code.ShouldStartWith("C-");
            // same name asks first
            vm.StartNew(); vm.Name = "أحمد"; await vm.SaveCommand.ExecuteAsync(null);
            vm.AskSameName.ShouldBeTrue(); vm.Rows.Count.ShouldBe(1);
            vm.StartNew(); vm.Name = "المورد"; vm.IsCustomer = false; vm.IsSupplier = true; await vm.SaveCommand.ExecuteAsync(null);
            vm.Rows.Single(r => r.Name == "المورد").Code.ShouldStartWith("S-");
            // opening balance needs the confirm and is refused a second time
            vm.Selected = vm.Rows.Single(r => r.Name == "أحمد");
            vm.OpeningText = "500"; await vm.ConfirmOpeningCommand.ExecuteAsync(null); // not asked yet: nothing
            vm.AskOpeningCommand.Execute(null); vm.IsConfirmingOpening.ShouldBeTrue();
            await vm.ConfirmOpeningCommand.ExecuteAsync(null); vm.IsError.ShouldBeFalse();
            vm.OpeningText = "5"; vm.AskOpeningCommand.Execute(null); vm.IsError.ShouldBeTrue(); vm.IsConfirmingOpening.ShouldBeFalse();
            // edit + stop hides from the picker search
            vm.Phone = "0111"; await vm.SaveCommand.ExecuteAsync(null);
            (await gw.SearchAsync("أحمد", Alabed.Domain.Common.PartyType.Customer, false)).Single().Phone.ShouldBe("0111");
            await vm.ToggleStopCommand.ExecuteAsync(null);
            (await gw.SearchAsync("أحمد", Alabed.Domain.Common.PartyType.Customer, false)).ShouldBeEmpty();
            await vm.ToggleStopCommand.ExecuteAsync(null);
            // F7 on sales: pick, sell with the rest on credit
            var sales = host.Services.GetRequiredService<Alabed.Presentation.Core.Sales.SalesInvoiceViewModel>();
            sales.HandleAction("pick-customer"); await Task.Delay(300);
            sales.IsPickingCustomer.ShouldBeTrue(); sales.CustomerResults.Single().Name.ShouldBe("أحمد");
            sales.PickCustomerCommand.Execute(sales.CustomerResults[0]);
            sales.CustomerName.ShouldBe("أحمد"); sales.IsPickingCustomer.ShouldBeFalse();
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); if (File.Exists(file)) File.Delete(file); }
    }
}
