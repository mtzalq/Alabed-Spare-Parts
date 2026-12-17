using Alabed.Application;
using Microsoft.Extensions.DependencyInjection;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.Purchases;
using Alabed.Presentation.Core.Sales;
using Shouldly;
using Xunit;

public class PurchaseInvoiceTests
{
    [Fact]
    public async Task Purchase_through_the_real_host_receives_stock_and_records_supplier_payment()
    {
        var file = Path.Combine(Path.GetTempPath(), $"alabed-{Guid.NewGuid():N}.db");
        try
        {
            using var host = AppHost.Build(file);
            await AppHost.InitializeDatabaseAsync(host.Services);
            await host.Services.GetRequiredService<Alabed.Presentation.Core.Settings.IInventorySettings>().SetTrackingAsync(true);
            Guid prod, pu, sup;
            using (var s = host.Services.CreateScope())
            {
                var cat = s.ServiceProvider.GetRequiredService<CatalogService>();
                var unit = await cat.CreateUnitAsync("قطعة");
                sup = await cat.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
                prod = await cat.CreateProductAsync("P1", "بلية", unit);
                pu = (await s.ServiceProvider.GetRequiredService<Alabed.Application.Abstractions.ICatalogRepository>().GetProductWithUnitsAsync(prod))!.Units.First().Id;
                await cat.CreatePaymentMethodAsync("خزينة اختبار");
            }
            var vm = host.Services.GetRequiredService<PurchaseInvoiceViewModel>();
            await vm.LoadAsync();
            await vm.SaveAndPostAsync(); vm.IsError.ShouldBeTrue(); vm.Message.ShouldContain("اختار المورد");
            await vm.OpenSupplierPickerAsync(); vm.SupplierResults.Count.ShouldBe(1);
            vm.PickSupplierCommand.Execute(vm.SupplierResults[0]); vm.SupplierId.ShouldBe(sup);
            vm.AddProduct(new ProductHit(prod, pu, "بلية", "قطعة"));
            await vm.SaveAndPostAsync(); vm.Message.ShouldContain("سعر الشراء");
            vm.Lines[0].QuantityText = "10"; vm.Lines[0].CostText = "5"; vm.ShippingText = "10";
            vm.Total.ToPounds().ShouldBe(60m);
            vm.PaidText = "100"; await vm.SaveAndPostAsync(); vm.Message.ShouldContain("أكبر");
            vm.PaidText = "20";
            vm.SelectedMethod.ShouldBeNull();   // two cash methods exist now: nothing is guessed, the cashier picks
            vm.SelectedMethod = vm.PaymentMethods.First(m => m.Name == "خزينة اختبار");   // premise change: this test used to rely on the first-in-list default
            await vm.SaveAndPostAsync();
            vm.IsError.ShouldBeFalse(); vm.PostedNumber.ShouldNotBeNull();
            using var s2 = host.Services.CreateScope();
            (await s2.ServiceProvider.GetRequiredService<PartyLedgerService>().GetBalanceAsync(sup)).ToPounds().ShouldBe(-40m);   // negative = we owe the supplier
            var q = await new ScopedStockCountGateway(host.Services.GetRequiredService<IServiceScopeFactory>()).BookQuantityAsync(prod);
            q.ToUnits().ShouldBe(10m);
            vm.NewInvoiceCommand.Execute(null); vm.PostedNumber.ShouldBeNull(); vm.Lines.ShouldBeEmpty();
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); if (File.Exists(file)) File.Delete(file); }
    }
}

public class NoPlaceholderTabsTests
{
    [Fact]
    public async Task Every_bottom_tab_opens_a_real_screen_and_hubs_navigate()
    {
        var file = Path.Combine(Path.GetTempPath(), $"alabed-{Guid.NewGuid():N}.db");
        try
        {
            using var host = AppHost.Build(file);
            await AppHost.InitializeDatabaseAsync(host.Services);
            var shell = host.Services.GetRequiredService<Alabed.Presentation.Core.ShellViewModel>();
            foreach (var tab in Alabed.Presentation.Core.NavCatalog.Tabs)
            {
                shell.Execute("nav:" + tab.Key);
                shell.CurrentScreen.ShouldNotBeOfType<Alabed.Presentation.Core.PlaceholderViewModel>(tab.Key);
            }
            shell.Execute("nav:accounts");
            var hub = shell.CurrentScreen.ShouldBeOfType<Alabed.Presentation.Core.Hub.HubViewModel>();
            foreach (var e in hub.Entries)
            {
                shell.Execute("nav:accounts"); hub.OpenCommand.Execute(e);
                shell.CurrentScreen.ShouldNotBeOfType<Alabed.Presentation.Core.PlaceholderViewModel>(e.Title);
                shell.CurrentScreen.ShouldNotBeOfType<Alabed.Presentation.Core.Hub.HubViewModel>(e.Title);
            }
            shell.Execute("nav:inventory");
            var inv = shell.CurrentScreen.ShouldBeOfType<Alabed.Presentation.Core.Hub.HubViewModel>();
            foreach (var e in inv.Entries)
            {
                shell.Execute("nav:inventory"); inv.OpenCommand.Execute(e);
                shell.CurrentScreen.ShouldNotBeOfType<Alabed.Presentation.Core.PlaceholderViewModel>(e.Title);
            }
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); if (File.Exists(file)) File.Delete(file); }
    }
}

public class PurchaseReturnTests
{
    [Fact]
    public async Task Supplier_return_through_the_real_host_sends_stock_back_and_reduces_what_we_owe()
    {
        var file = Path.Combine(Path.GetTempPath(), $"alabed-{Guid.NewGuid():N}.db");
        try
        {
            using var host = AppHost.Build(file);
            await AppHost.InitializeDatabaseAsync(host.Services);
            await host.Services.GetRequiredService<Alabed.Presentation.Core.Settings.IInventorySettings>().SetTrackingAsync(true);
            Guid prod, pu, sup;
            using (var s = host.Services.CreateScope())
            {
                var cat = s.ServiceProvider.GetRequiredService<CatalogService>();
                var unit = await cat.CreateUnitAsync("قطعة");
                sup = await cat.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
                prod = await cat.CreateProductAsync("P1", "بلية", unit);
                pu = (await s.ServiceProvider.GetRequiredService<Alabed.Application.Abstractions.ICatalogRepository>().GetProductWithUnitsAsync(prod))!.Units.First().Id;
            }
            var pv = host.Services.GetRequiredService<PurchaseInvoiceViewModel>(); await pv.LoadAsync();
            await pv.OpenSupplierPickerAsync(); pv.PickSupplierCommand.Execute(pv.SupplierResults[0]);
            pv.AddProduct(new ProductHit(prod, pu, "بلية", "قطعة")); pv.Lines[0].QuantityText = "10"; pv.Lines[0].CostText = "5";
            await pv.SaveAndPostAsync(); pv.IsError.ShouldBeFalse();

            var vm = host.Services.GetRequiredService<Alabed.Presentation.Core.Returns.PurchaseReturnViewModel>();
            vm.InvoiceNumberText = "999"; await vm.LoadAsync(); vm.IsError.ShouldBeTrue(); vm.Message.ShouldContain("فاتورة شراء");
            vm.InvoiceNumberText = pv.PostedNumber!; await vm.LoadAsync(); vm.IsError.ShouldBeFalse(); vm.InvoiceTitle.ShouldContain("المورد");
            vm.Lines[0].QuantityText = "4"; vm.Reason = "تالف";
            await vm.PostAsync(); vm.IsError.ShouldBeFalse(); vm.IsPosted.ShouldBeTrue(); vm.Message.ShouldContain("المورد");
            using var s2 = host.Services.CreateScope();
            (await s2.ServiceProvider.GetRequiredService<PartyLedgerService>().GetBalanceAsync(sup)).ToPounds().ShouldBe(-30m);
            (await new ScopedStockCountGateway(host.Services.GetRequiredService<IServiceScopeFactory>()).BookQuantityAsync(prod)).ToUnits().ShouldBe(6m);
            vm.VoidReason = "غلط"; await vm.VoidAsync(); vm.IsVoided.ShouldBeTrue();
            using var s3 = host.Services.CreateScope();
            (await s3.ServiceProvider.GetRequiredService<PartyLedgerService>().GetBalanceAsync(sup)).ToPounds().ShouldBe(-50m);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); if (File.Exists(file)) File.Delete(file); }
    }
}

public class ItemImportTests
{
    [Fact]
    public async Task Sample_file_imports_1083_unique_names_with_no_price_or_stock_and_second_run_adds_nothing()
    {
        var file = Path.Combine(Path.GetTempPath(), $"alabed-{Guid.NewGuid():N}.db");
        try
        {
            using var host = AppHost.Build(file);   // real mode: starts empty
            await AppHost.InitializeDatabaseAsync(host.Services);
            var gw = host.Services.GetRequiredService<Alabed.Presentation.Core.Import.IItemImportGateway>();
            (await gw.ExistingNamesAsync()).Count.ShouldBe(0);
            var vm = new Alabed.Presentation.Core.Import.ItemImportViewModel(gw);
            await vm.PreviewFileAsync(Path.Combine(AppContext.BaseDirectory, "TestData", "sample-items.txt"));
            vm.IsError.ShouldBeFalse(); vm.NewCount.ShouldBe(1083); vm.Sample.Count.ShouldBe(8);
            await vm.ConfirmImportCommand.ExecuteAsync(null); vm.IsDone.ShouldBeFalse();   // must ask first
            vm.AskConfirmCommand.Execute(null); vm.IsConfirming.ShouldBeTrue();
            await vm.ConfirmImportCommand.ExecuteAsync(null);
            vm.IsDone.ShouldBeTrue(); vm.Message.ShouldContain("اتضاف 1083 صنف"); vm.Message.ShouldContain("الأسعار");
            (await gw.ExistingNamesAsync()).Count.ShouldBe(1083);
            using (var s = host.Services.CreateScope())
            {
                var all = await s.ServiceProvider.GetRequiredService<Alabed.Application.Abstractions.ICatalogRepository>().ListProductsAsync();
                all.Select(p => p.Code).Distinct().Count().ShouldBe(1083);
            }
            var again = new Alabed.Presentation.Core.Import.ItemImportViewModel(gw);
            await again.PreviewFileAsync(Path.Combine(AppContext.BaseDirectory, "TestData", "sample-items.txt"));
            again.NewCount.ShouldBe(0); again.PreviewText.ShouldContain("موجود عندك أصلا");
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); if (File.Exists(file)) File.Delete(file); }
    }

    [Fact]
    public async Task Csv_and_xlsx_files_are_read_by_the_name_column_and_bad_files_say_so_in_arabic()
    {
        var dir = Path.Combine(Path.GetTempPath(), "rw-imp-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
        try
        {
            var csv = Path.Combine(dir, "a.csv"); File.WriteAllText(csv, "code,name\n1,\"بلية, كبيرة\"\n2,شمعة\n3,  \n4,شمعة\n");
            var xlsx = Path.Combine(dir, "a.xlsx");
            using (var z = System.IO.Compression.ZipFile.Open(xlsx, System.IO.Compression.ZipArchiveMode.Create))
            {
                void Put(string n, string t) { using var w = new StreamWriter(z.CreateEntry(n).Open()); w.Write(t); }
                Put("xl/sharedStrings.xml", "<sst xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><si><t>الاسم</t></si><si><t>فلتر</t></si><si><t>سلسلة</t></si></sst>");
                Put("xl/worksheets/sheet1.xml", "<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData><row r=\"1\"><c r=\"A1\" t=\"s\"><v>0</v></c></row><row r=\"2\"><c r=\"A2\" t=\"s\"><v>1</v></c></row><row r=\"3\"><c r=\"A3\" t=\"s\"><v>2</v></c></row></sheetData></worksheet>");
            }
            using var host = AppHost.Build(Path.Combine(dir, "t.db")); await AppHost.InitializeDatabaseAsync(host.Services);
            var gw = host.Services.GetRequiredService<Alabed.Presentation.Core.Import.IItemImportGateway>();
            var v1 = new Alabed.Presentation.Core.Import.ItemImportViewModel(gw); await v1.PreviewFileAsync(csv);
            v1.NewCount.ShouldBe(2); v1.PreviewText.ShouldContain("مكرر"); v1.PreviewText.ShouldContain("فاضي");
            var v2 = new Alabed.Presentation.Core.Import.ItemImportViewModel(gw); await v2.PreviewFileAsync(xlsx);
            v2.NewCount.ShouldBe(2);
            var bad = Path.Combine(dir, "a.pdf"); File.WriteAllText(bad, "x");
            var v3 = new Alabed.Presentation.Core.Import.ItemImportViewModel(gw); await v3.PreviewFileAsync(bad);
            v3.IsError.ShouldBeTrue(); v3.Message.ShouldContain("txt");
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); try { Directory.Delete(dir, true); } catch { } }
    }
}

public class V25ReportsTests
{
    [Fact]
    public async Task Installments_income_statement_balance_sheet_and_expiring_reports_run_through_the_real_host()
    {
        var file = Path.Combine(Path.GetTempPath(), $"alabed-{Guid.NewGuid():N}.db");
        try
        {
            using var host = AppHost.Build(file, extra: services => services.AddSingleton<Alabed.Application.Abstractions.ISystemClock>(new WarehouseGateClock()));
            await AppHost.InitializeDatabaseAsync(host.Services);
            Guid cust, wh;
            var day = new WarehouseGateClock().Today;
            using (var s = host.Services.CreateScope())
            {
                var sp = s.ServiceProvider; var cat = sp.GetRequiredService<CatalogService>();
                wh = await cat.CreateWarehouseAsync("الرئيسي");
                await sp.GetRequiredService<SettingsService>().SetTrackInventoryAsync(true);   // COGS and stock value need stock movements
                var unit = await cat.CreateUnitAsync("قطعة");
                cust = await cat.CreatePartyAsync("C1", "عميل", PartyType.Customer);
                var sup = await cat.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
                var prod = await cat.CreateProductAsync("P1", "بلية", unit);
                var pu = (await sp.GetRequiredService<Alabed.Application.Abstractions.ICatalogRepository>().GetProductWithUnitsAsync(prod))!.Units.First().Id;
                var pid = await sp.GetRequiredService<PurchaseInvoiceService>().CreateDraftAsync(new CreatePurchaseInvoiceInput(day, sup, null, wh, null, null, [new InvoiceLineInput(prod, pu, 100m, 5m)]));
                await sp.GetRequiredService<PurchaseInvoiceService>().PostAsync(pid);
                var sid = await sp.GetRequiredService<SalesInvoiceService>().CreateDraftAsync(new CreateSalesInvoiceInput(day, cust, null, wh, null, null, [new InvoiceLineInput(prod, pu, 10m, 100m)]));
                await sp.GetRequiredService<SalesInvoiceService>().PostAsync(sid, new PostSalesOptions(ReceivedAmount: 0m, AllowCreditRemainder: true));
                await sp.GetRequiredService<InstallmentService>().SetScheduleAsync(sid, [new InstallmentInput(day.AddDays(-5), 400m), new InstallmentInput(day.AddDays(20), 600m)]);
            }
            var gw = host.Services.GetRequiredService<Alabed.Presentation.Core.Reports.IReportsGateway>();
            var t1 = await gw.RunAsync(Alabed.Presentation.Core.Reports.ReportKind.DueInstallments, null, day, day);
            t1.Rows.Count.ShouldBe(2); t1.Rows[0][6].ShouldContain("متأخر 5 يوم"); t1.Rows[1][6].ShouldContain("لسه"); t1.Summary[0].ShouldContain("1,000.00"); t1.Summary[1].ShouldContain("400.00");
            var t2 = await gw.RunAsync(Alabed.Presentation.Core.Reports.ReportKind.IncomeStatement, null, day, day);
            t2.Rows.Single(r => r[0] == "المبيعات")[1].ShouldBe("1,000.00"); t2.Rows.Single(r => r[0] == "تكلفة البضاعة المباعة")[1].ShouldBe("50.00"); t2.Rows.Single(r => r[0] == "صافي الربح")[1].ShouldBe("950.00");
            var t3 = await gw.RunAsync(Alabed.Presentation.Core.Reports.ReportKind.BalanceSheet, null, day, day);
            t3.Rows.Single(r => r[0] == "المخزون")[1].ShouldBe("450.00"); t3.Rows.Single(r => r[0] == "مديونيات العملاء")[1].ShouldBe("1,000.00");
            var t4 = await gw.RunAsync(Alabed.Presentation.Core.Reports.ReportKind.ExpiringBatches, null, day, day);
            t4.Rows.ShouldBeEmpty(); t4.Summary[0].ShouldContain("مفيش");
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); if (File.Exists(file)) File.Delete(file); }
    }
}

public class TransferScreenTests
{
    [Fact]
    public async Task Treasury_and_stock_transfers_through_the_real_host_and_hub_shows_warehouse_transfer_only_when_tracking_is_on()
    {
        var file = Path.Combine(Path.GetTempPath(), $"alabed-{Guid.NewGuid():N}.db");
        try
        {
            using var host = AppHost.Build(file);
            await AppHost.InitializeDatabaseAsync(host.Services);
            Guid prod, pu, sup, bank, cash;
            var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo")));
            using (var s = host.Services.CreateScope())
            {
                var cat = s.ServiceProvider.GetRequiredService<CatalogService>();
                var unit = await cat.CreateUnitAsync("قطعة");
                sup = await cat.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
                prod = await cat.CreateProductAsync("P1", "بلية", unit);
                pu = (await s.ServiceProvider.GetRequiredService<Alabed.Application.Abstractions.ICatalogRepository>().GetProductWithUnitsAsync(prod))!.Units.First().Id;
                bank = await cat.CreatePaymentMethodAsync("بنك");
                cash = (await s.ServiceProvider.GetRequiredService<Alabed.Application.Abstractions.ICatalogRepository>().ListPaymentMethodsAsync()).First(m => m.Name == "نقدي").Id;
            }
            // hub: tracking is always on (no-negative rule), so the warehouse transfer is always listed
            var shell = host.Services.GetRequiredService<Alabed.Presentation.Core.ShellViewModel>();
            shell.Execute("nav:inventory"); var hub = (Alabed.Presentation.Core.Hub.HubViewModel)shell.CurrentScreen;
            await hub.RefreshAsync(); hub.Visible.Any(e => e.Target.Key == "stock-transfer").ShouldBeTrue();

            // stock: buy 10 into the main warehouse, move 4 to a new warehouse
            var pv = host.Services.GetRequiredService<PurchaseInvoiceViewModel>(); await pv.LoadAsync();
            await pv.OpenSupplierPickerAsync(); pv.PickSupplierCommand.Execute(pv.SupplierResults[0]);
            pv.AddProduct(new ProductHit(prod, pu, "بلية", "قطعة")); pv.Lines[0].QuantityText = "10"; pv.Lines[0].CostText = "5"; await pv.SaveAndPostAsync(); pv.IsError.ShouldBeFalse();
            var st = host.Services.GetRequiredService<Alabed.Presentation.Core.Transfers.StockTransferViewModel>(); await st.LoadAsync();
            st.Warehouses.Count.ShouldBe(1); st.Message.ShouldContain("مخزنين");
            await st.TransferAsync(); st.IsError.ShouldBeTrue();
            st.NewWarehouseName = "الفرع"; await st.AddWarehouseAsync(); st.Warehouses.Count.ShouldBe(2); st.ToWarehouse.ShouldBeNull(); st.FromWarehouse!.IsMain.ShouldBeTrue();   // PO-64/65: adding a warehouse never changes a side; the source opened as the explicit main (first warehouse is main by rule)
            st.FromWarehouse = st.Warehouses.First(w => w.Name == "الفرع"); await st.SetMainAsync(); st.IsError.ShouldBeFalse(); st.FromWarehouse!.Name.ShouldBe("الفرع"); st.FromWarehouse.IsMain.ShouldBeTrue(); st.Warehouses.Count(w => w.IsMain).ShouldBe(1);   // real host: switching main keeps exactly one
            st.FromWarehouse = st.Warehouses.First(w => w.Name != "الفرع"); await st.SetMainAsync(); st.Warehouses.Single(w => w.IsMain).Name.ShouldNotBe("الفرع");   // and back
            st.FromWarehouse = st.Warehouses.First(w => w.Name != "الفرع"); st.ToWarehouse = st.Warehouses.First(w => w.Name == "الفرع");
            st.AddProduct(new ProductHit(prod, pu, "بلية", "قطعة")); st.Lines[0].QuantityText = "x"; await st.TransferAsync(); st.IsError.ShouldBeTrue(); st.Message.ShouldContain("الكمية");
            st.Lines[0].QuantityText = "4"; await st.TransferAsync(); st.IsError.ShouldBeFalse(); st.Lines.ShouldBeEmpty();
            var gw = new ScopedStockCountGateway(host.Services.GetRequiredService<IServiceScopeFactory>());
            (await gw.BookQuantityAsync(prod)).ToUnits().ShouldBe(6m);   // main warehouse book quantity: 10 bought, 4 moved out

            // treasury: move 100 cash -> bank, then the daily treasury report shows the columns
            var tt = host.Services.GetRequiredService<Alabed.Presentation.Core.Transfers.TreasuryTransferViewModel>(); await tt.LoadAsync();
            tt.FromMethod = tt.Methods.First(m => m.Id == cash); tt.ToMethod = tt.Methods.First(m => m.Id == bank);
            await tt.TransferAsync(); tt.IsError.ShouldBeTrue(); tt.Message.ShouldContain("مبلغ");
            tt.ToMethod = tt.FromMethod; tt.AmountText = "100"; await tt.TransferAsync(); tt.Message.ShouldContain("مختلفين");
            tt.ToMethod = tt.Methods.First(m => m.Id == bank); await tt.TransferAsync(); tt.IsError.ShouldBeFalse(); tt.Rows.Count.ShouldBe(1);
            var rep = await host.Services.GetRequiredService<Alabed.Presentation.Core.Reports.IReportsGateway>().RunAsync(Alabed.Presentation.Core.Reports.ReportKind.DailyTreasury, null, day, day);
            rep.Headers.ShouldContain("تحويل وارد"); rep.Headers.ShouldContain("تحويل صادر");
            var bankRow = rep.Rows.Single(r => r[0] == "بنك"); bankRow[5].ShouldBe("100.00"); bankRow[6].ShouldBe("0.00");
            var cashRow = rep.Rows.Single(r => r[0] == "نقدي"); cashRow[6].ShouldBe("100.00");
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); if (File.Exists(file)) File.Delete(file); }
    }

    // Owner flow (A): the supplier box is a search box - suggestions while typing, Enter picks,
    // Enter on an unknown name asks "مورد مش موجود، تحب تضيفه؟" and نعم adds him inline.
    [Fact]
    public async Task Supplier_box_suggests_picks_and_adds_an_unknown_supplier_inline()
    {
        var file = Path.Combine(Path.GetTempPath(), $"alabed-{Guid.NewGuid():N}.db");
        try
        {
            using var host = AppHost.Build(file);
            await AppHost.InitializeDatabaseAsync(host.Services);
            Guid sup;
            using (var s = host.Services.CreateScope())
                sup = await s.ServiceProvider.GetRequiredService<CatalogService>().CreatePartyAsync("S1", "مورد موجود", PartyType.Supplier);
            var vm = host.Services.GetRequiredService<PurchaseInvoiceViewModel>();
            await vm.LoadAsync();

            vm.SupplierSearch = "مو"; await vm.SupplierSearchTask;
            vm.IsPickingSupplier.ShouldBeTrue();
            vm.SupplierResults.ShouldContain(r => r.Id == sup);
            vm.SupplierHighlight.ShouldBe(0);
            vm.MoveSupplierHighlight(1); vm.SupplierHighlight.ShouldBe(0);          // clamped, only one result
            await vm.CommitSupplierSearchAsync();
            vm.SupplierId.ShouldBe(sup); vm.IsPickingSupplier.ShouldBeFalse(); vm.SupplierSearch.ShouldBe("مورد موجود");

            vm.NewInvoice();
            vm.SupplierSearch = "مورد جديد"; await vm.SupplierSearchTask;
            vm.IsPickingSupplier.ShouldBeFalse();                                    // no suggestions
            await vm.CommitSupplierSearchAsync();
            vm.IsConfirmingNewSupplier.ShouldBeTrue();                               // "مورد مش موجود، تحب تضيفه؟"
            await vm.ConfirmNewSupplierCommand.ExecuteAsync(null);
            vm.IsConfirmingNewSupplier.ShouldBeFalse();
            vm.SupplierId.ShouldNotBeNull(); vm.SupplierName.ShouldBe("مورد جديد"); vm.IsError.ShouldBeFalse();
            using (var s = host.Services.CreateScope())
                (await s.ServiceProvider.GetRequiredService<Alabed.Application.Abstractions.ICatalogRepository>().ListPartiesAsync())
                    .ShouldContain(p => p.Name == "مورد جديد" && p.Type == PartyType.Supplier);

            // cancel path: unknown name again, "لا" keeps him out
            vm.NewInvoice();
            vm.SupplierSearch = "مورد مش هيتسجل"; await vm.SupplierSearchTask;
            await vm.CommitSupplierSearchAsync();
            vm.IsConfirmingNewSupplier.ShouldBeTrue();
            vm.CancelNewSupplierCommand.Execute(null);
            vm.IsConfirmingNewSupplier.ShouldBeFalse(); vm.SupplierId.ShouldBeNull();
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); if (File.Exists(file)) File.Delete(file); }
    }
}

public class PurchaseVoidTests
{
    // PO-20/21 through the production gateway: post a purchase, void it from the screen, movements reversed.
    [Fact]
    public async Task A_posted_purchase_is_voided_with_a_reason_through_the_real_host()
    {
        var file = Path.Combine(Path.GetTempPath(), $"alabed-{Guid.NewGuid():N}.db");
        try
        {
            using var host = AppHost.Build(file);
            await AppHost.InitializeDatabaseAsync(host.Services);
            Guid prod, pu;
            using (var s = host.Services.CreateScope())
            {
                var cat = s.ServiceProvider.GetRequiredService<CatalogService>();
                var unit = await cat.CreateUnitAsync("قطعة");
                await cat.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
                prod = await cat.CreateProductAsync("P1", "بلية", unit);
                pu = (await s.ServiceProvider.GetRequiredService<Alabed.Application.Abstractions.ICatalogRepository>().GetProductWithUnitsAsync(prod))!.Units.First().Id;
            }
            var vm = host.Services.GetRequiredService<PurchaseInvoiceViewModel>();
            await vm.LoadAsync();
            await vm.OpenSupplierPickerAsync();
            vm.PickSupplierCommand.Execute(vm.SupplierResults[0]);
            vm.AddProduct(new ProductHit(prod, pu, "بلية", "قطعة"));
            vm.Lines[0].QuantityText = "10"; vm.Lines[0].CostText = "5";
            await vm.SaveAndPostAsync();
            vm.PostedNumber.ShouldNotBeNull();

            vm.OpenVoidDialogCommand.Execute(null);
            vm.VoidDialog.ShouldNotBeNull();
            vm.VoidDialog.ConfirmCommand.CanExecute(null).ShouldBeFalse();   // a written reason is mandatory
            vm.VoidDialog.Reason = "غلط في الكمية";
            await vm.VoidDialog.ConfirmCommand.ExecuteAsync(null);
            vm.VoidDialog.ShouldBeNull();
            using var s2 = host.Services.CreateScope();
            var repo = s2.ServiceProvider.GetRequiredService<Alabed.Application.Abstractions.IPurchaseInvoiceRepository>();
            var all = await repo.SearchAsync(null, null, null, null, null, 10);
            all.Single().Status.ShouldBe(Alabed.Domain.Common.DocumentStatus.Voided);
            var moves = await s2.ServiceProvider.GetRequiredService<Alabed.Application.Abstractions.IStockRepository>().GetMovementsAsync(prod);
            moves.Select(m => m.BaseQuantity.Thousandths).Sum().ShouldBe(0);   // the void reversed the received stock
        }
        finally { foreach (var x in new[] { file, file + "-wal", file + "-shm" }) if (File.Exists(x)) File.Delete(x); }
    }
}
