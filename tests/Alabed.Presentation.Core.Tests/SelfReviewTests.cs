using Microsoft.Extensions.DependencyInjection;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Alabed.Presentation.Core;
using Alabed.Presentation.Core.Sales;
using Shouldly;
using Xunit;

/// <summary>User-side walk on a brand-new database: every screen opens, empty lists do not throw, and an unposted invoice is noticed before closing.</summary>
public class SelfReviewTests
{
    [Fact] public async Task Every_screen_opens_on_a_fresh_database_and_nothing_throws()
    {
        var f = Path.Combine(Path.GetTempPath(), $"alabed-sr-{Guid.NewGuid():N}.db");
        var h = AppHost.Build(f);
        try
        {
            await AppHost.InitializeDatabaseAsync(h.Services);
            var shell = h.Services.GetRequiredService<ShellViewModel>();
            foreach (var item in NavCatalog.Tabs.Concat(NavCatalog.MoreItems.Where(i => i.Key is not ("training" or "training-wipe" or "logout"))))
            {
                shell.NavigateCommand.Execute(item);
                shell.CurrentScreen.ShouldNotBeNull(item.Key);
                await Task.Delay(150);
            }
            shell.HasUnfinishedInvoice.ShouldBeFalse();
            // empty-state actions
            var sales = (SalesInvoiceViewModel)h.Services.GetRequiredService<SalesInvoiceViewModel>();
            await sales.SaveAndPostAsync(); sales.IsError.ShouldBeTrue(); sales.StatusMessage.ShouldNotBeNullOrWhiteSpace();
            var reports = h.Services.GetRequiredService<Alabed.Presentation.Core.Reports.ReportsViewModel>();
            await reports.LoadAsync(); await reports.RunAsync();
        }
        finally { h.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); foreach (var x in new[] { f, f + "-wal", f + "-shm" }) if (File.Exists(x)) File.Delete(x); }
    }

    [Fact] public async Task An_unposted_invoice_with_lines_is_reported_so_the_app_can_ask_before_closing()
    {
        var f = Path.Combine(Path.GetTempPath(), $"alabed-sr-{Guid.NewGuid():N}.db");
        var h = AppHost.Build(f);
        try
        {
            await AppHost.InitializeDatabaseAsync(h.Services);
            var shell = h.Services.GetRequiredService<ShellViewModel>();
            shell.NavigateCommand.Execute(NavCatalog.Sales);
            var sales = (SalesInvoiceViewModel)shell.CurrentScreen!;
            shell.HasUnfinishedInvoice.ShouldBeFalse();
            var hit = await h.Services.GetRequiredService<IQuickAddGateway>().CreateAsync("صنف مسودة", "", Money.FromPiastres(1000));
            await TestSeed.SeedStockAsync(h.Services, hit.ProductId, 100);   // no-negative rule
            await sales.AddProductAsync(hit);
            shell.HasUnfinishedInvoice.ShouldBeTrue();
        }
        finally { h.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); foreach (var x in new[] { f, f + "-wal", f + "-shm" }) if (File.Exists(x)) File.Delete(x); }
    }

    [Fact] public async Task Manual_7m_price_rounding_bad_input_and_oem_search_variants()
    {
        var f = Path.Combine(Path.GetTempPath(), $"alabed-sr-{Guid.NewGuid():N}.db");
        var h = AppHost.Build(f);
        try
        {
            await AppHost.InitializeDatabaseAsync(h.Services);
            var vm = h.Services.GetRequiredService<Alabed.Presentation.Core.Products.ProductCardViewModel>();
            vm.Name = "رولمان"; vm.PriceText = "12.345"; vm.Oem = "AB-1234 X"; vm.AliasesText = "مسمار إيطالي"; await vm.SaveAsync();
            vm.IsError.ShouldBeFalse(vm.Message);
            var gw = h.Services.GetRequiredService<Alabed.Presentation.Core.Products.IProductCardGateway>();
            var d = (await gw.SearchAsync("رولمان")).Single(); d.Price!.Value.Piastres.ShouldBe(1235);   // 12.345 -> 12.35
            vm.Name = "س"; vm.PriceText = "-5"; await vm.SaveAsync(); vm.IsError.ShouldBeTrue();
            vm.PriceText = "abc"; await vm.SaveAsync(); vm.IsError.ShouldBeTrue();
            var search = h.Services.GetRequiredService<IProductSearch>();
            foreach (var q in new[] { "AB-1234 X", "ab 1234 x", "AB1234X", "1234", "مسمار ايطالي", "مسمار إيطالى", "رولمان" })
                (await search.SearchAsync(q, 10)).ShouldContain(x => x.Name == "رولمان", q);
        }
        finally { h.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); foreach (var x in new[] { f, f + "-wal", f + "-shm" }) if (File.Exists(x)) File.Delete(x); }
    }
}

public class ShellReviewTests
{
    [Fact] public async Task A_failing_list_load_shows_a_plain_arabic_message_and_the_next_navigation_clears_it()
    {
        var shell = new ShellViewModel();
        await shell.LoadSafelyAsync(() => throw new InvalidOperationException("SQLite Error 5: 'database is locked'"));
        shell.HasLoadError.ShouldBeTrue();
        shell.LoadError.ShouldContain("افتحها تاني");
        shell.LoadError.ShouldNotContain("SQLite");
        shell.NavigateCommand.Execute(NavCatalog.Sales);
        shell.HasLoadError.ShouldBeFalse();
    }

    [Fact] public void Esc_on_help_goes_back_to_the_screen_the_user_came_from()
    {
        var shell = new ShellViewModel(i => i.Key == "help" ? new Alabed.Presentation.Core.Help.HelpViewModel(null) : new PlaceholderViewModel(i));
        shell.NavigateCommand.Execute(NavCatalog.Sales);
        shell.Execute("help");
        shell.Current.Key.ShouldBe("help");
        shell.GoBackFromHelp().ShouldBeTrue();
        shell.Current.Key.ShouldBe("sales");
        shell.GoBackFromHelp().ShouldBeFalse();
    }
}

public class HeaderTests
{
    [Fact] public async Task Header_shop_name_follows_Settings()
    {
        var f = Path.Combine(Path.GetTempPath(), $"alabed-hd-{Guid.NewGuid():N}.db");
        var h = AppHost.Build(f);
        try
        {
            await AppHost.InitializeDatabaseAsync(h.Services);
            var shell = h.Services.GetRequiredService<ShellViewModel>();
            var st = h.Services.GetRequiredService<Alabed.Presentation.Core.Settings.PrintSettingsState>();
            await st.UpdateAsync(st.Current with { ShopName = "محل الأمانة" });
            shell.ShopName.ShouldBe("محل الأمانة");
        }
        finally { h.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); foreach (var x in new[] { f, f + "-wal", f + "-shm" }) if (File.Exists(x)) File.Delete(x); }
    }
}
