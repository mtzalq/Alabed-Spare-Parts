using Microsoft.Extensions.DependencyInjection;
using Alabed.Composition;
using Alabed.Presentation.Core.Sales;
using Alabed.Presentation.Core.Settings;
using Shouldly;
using Xunit;

public class SettingsTests
{
    static async Task<(Microsoft.Extensions.Hosting.IHost, string)> Start()
    {
        var f = Path.Combine(Path.GetTempPath(), $"alabed-set-{Guid.NewGuid():N}.db");
        var h = AppHost.Build(f); await AppHost.InitializeDatabaseAsync(h.Services); return (h, f);
    }
    static void Cleanup(Microsoft.Extensions.Hosting.IHost h, string f)
    { h.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); foreach (var x in new[] { f, f + "-wal", f + "-shm" }) if (File.Exists(x)) File.Delete(x); }

    [Fact] public async Task Defaults_then_save_then_survive_a_restart_on_the_same_file()
    {
        var (h, f) = await Start();
        try
        {
            var state = h.Services.GetRequiredService<PrintSettingsState>();
            state.Current.ShopName.ShouldBe("العابد لقطع الغيار"); state.Current.Paper.ShouldBe("A5"); state.Current.SilentPrintOnPost.ShouldBeFalse();
            var vm = new SettingsViewModel(state) { ShopName = " ورشة النور ", Address = "المنيا", Phone = "0100", PaperKey = "R80", SilentPrintOnPost = true };
            await vm.SaveCommand.ExecuteAsync(null);
            vm.IsError.ShouldBeFalse();
            h.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

            using var again = AppHost.Build(f);
            await AppHost.InitializeDatabaseAsync(again.Services);
            var s2 = again.Services.GetRequiredService<PrintSettingsState>().Current;
            (s2.ShopName, s2.Address, s2.Phone, s2.Paper, s2.SilentPrintOnPost).ShouldBe(("ورشة النور", "المنيا", "0100", "R80", true));
            s2.PaperKind.ShouldBe(Alabed.Printing.PaperKind.Receipt80); s2.Details.ShouldBe("المنيا · 0100");
        }
        finally { Cleanup(h, f); }
    }

    [Fact] public async Task Empty_shop_name_is_refused_with_a_clear_message()
    {
        var (h, f) = await Start();
        try
        {
            var vm = new SettingsViewModel(h.Services.GetRequiredService<PrintSettingsState>()) { ShopName = "  " };
            await vm.SaveCommand.ExecuteAsync(null);
            vm.IsError.ShouldBeTrue(); vm.Message.ShouldContain("اسم المحل");
            h.Services.GetRequiredService<PrintSettingsState>().Current.ShopName.ShouldBe("العابد لقطع الغيار");
        }
        finally { Cleanup(h, f); }
    }

    [Fact] public async Task Printed_header_and_silent_flag_follow_the_saved_settings()
    {
        var (h, f) = await Start();
        try
        {
            var state = h.Services.GetRequiredService<PrintSettingsState>();
            await state.UpdateAsync(new PrintSettings("محل الأمل", "ملاوي", "0111", "A4", true));
            var vm = h.Services.GetRequiredService<SalesInvoiceViewModel>();
            var m = vm.BuildPrintModel("9");
            m.ShopName.ShouldBe("محل الأمل"); m.ShopDetails.ShouldNotContain("تجريبي"); m.ShopDetails.ShouldBe("ملاوي · 0111");
        }
        finally { Cleanup(h, f); }
    }

    [Fact] public async Task Settings_tab_shows_the_settings_screen()
    {
        var (h, f) = await Start();
        try
        {
            var shell = h.Services.GetRequiredService<Alabed.Presentation.Core.ShellViewModel>();
            shell.Execute("nav:settings");
            shell.CurrentScreen.ShouldBeOfType<SettingsViewModel>();
        }
        finally { Cleanup(h, f); }
    }

    [Fact] public async Task Invoice_behind_a_dialog_is_disabled_until_it_closes()
    {
        var (h, f) = await Start();
        try
        {
            var vm = h.Services.GetRequiredService<SalesInvoiceViewModel>();
            vm.HasNoDialog.ShouldBeTrue();
            var seen = new List<string?>(); vm.PropertyChanged += (_, e) => seen.Add(e.PropertyName);
            vm.OpenQuickAdd();
            vm.HasNoDialog.ShouldBeFalse(); seen.ShouldContain(nameof(SalesInvoiceViewModel.HasNoDialog));
            vm.QuickAdd!.CancelCommand.Execute(null);
            vm.HasNoDialog.ShouldBeTrue();
        }
        finally { Cleanup(h, f); }
    }
}
