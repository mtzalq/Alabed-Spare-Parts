using Microsoft.Extensions.DependencyInjection;
using Alabed.Composition;
using Alabed.Presentation.Core.Settings;
using Alabed.Presentation.Core.Setup;
using Shouldly;
using Xunit;

public class FirstRunTests
{
    sealed class FakeHost : IFirstRunHost
    {
        public string? Printer = "Epson L3250"; public PrintSettings? Printed; public bool Fail;
        public string? DefaultPrinterName() => Printer;
        public void PrintTestPage(PrintSettings s) { if (Fail) throw new InvalidOperationException("no printer"); Printed = s; }
    }
    static async Task<(Microsoft.Extensions.Hosting.IHost, string, PrintSettingsState)> Start()
    {
        var f = Path.Combine(Path.GetTempPath(), $"alabed-fr-{Guid.NewGuid():N}.db");
        var h = AppHost.Build(f); await AppHost.InitializeDatabaseAsync(h.Services);
        return (h, f, h.Services.GetRequiredService<PrintSettingsState>());
    }
    static void Cleanup(Microsoft.Extensions.Hosting.IHost h, string f)
    { h.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); foreach (var x in new[] { f, f + "-wal", f + "-shm" }) if (File.Exists(x)) File.Delete(x); }

    [Fact] public async Task Fresh_database_is_not_set_up_then_finishing_saves_everything_and_survives_a_restart()   // T-SYS-13a (logic only)
    {
        var (h, f, state) = await Start();
        try
        {
            state.Current.SetupDone.ShouldBeFalse();
            var dir = Path.Combine(Path.GetTempPath(), "rw-bk-" + Guid.NewGuid().ToString("N"));
            var vm = new FirstRunViewModel(state, new FakeHost());
            vm.PrinterText.ShouldContain("Epson L3250"); vm.ShopName.ShouldBe("");
            var done = false; vm.Completed += () => done = true;
            await vm.FinishAsync(); vm.IsError.ShouldBeTrue(); done.ShouldBeFalse(); vm.Message.ShouldContain("اسم المحل");
            vm.ShopName = "ورشة النور"; vm.Address = "ملوي"; vm.Phone = "0100"; vm.PaperKey = "R80"; vm.BackupFolder = dir;
            await vm.FinishAsync();
            vm.IsError.ShouldBeFalse(vm.Message); done.ShouldBeTrue(); Directory.Exists(dir).ShouldBeTrue();
            h.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            using var again = AppHost.Build(f); await AppHost.InitializeDatabaseAsync(again.Services);
            var s = again.Services.GetRequiredService<PrintSettingsState>().Current;
            s.SetupDone.ShouldBeTrue(); s.ShopName.ShouldBe("ورشة النور"); s.Paper.ShouldBe("R80"); s.BackupFolder.ShouldBe(dir); s.Phone.ShouldBe("0100");
            Directory.Delete(dir);
        }
        finally { Cleanup(h, f); }
    }

    [Fact] public async Task Test_print_uses_the_typed_values_and_a_failure_is_a_plain_message()
    {
        var (h, f, state) = await Start();
        try
        {
            var host = new FakeHost(); var vm = new FirstRunViewModel(state, host);
            vm.TestPrint(); vm.IsError.ShouldBeTrue();
            vm.ShopName = "محل"; vm.PaperKey = "A4"; vm.TestPrint();
            vm.IsError.ShouldBeFalse(); host.Printed!.ShopName.ShouldBe("محل"); host.Printed.Paper.ShouldBe("A4");
            host.Fail = true; vm.TestPrint(); vm.IsError.ShouldBeTrue(); vm.Message.ShouldContain("مطبعتش");
            new FirstRunViewModel(state, new FakeHost { Printer = null }).PrinterText.ShouldContain("مفيش طابعة");
            (await Task.Run(() => FirstRunViewModel.CheckFolder("/proc/nope/x"))).ShouldNotBeNull();
        }
        finally { Cleanup(h, f); }
    }

    [Fact] public async Task Skip_does_not_mark_setup_done_and_settings_save_keeps_backup_folder()
    {
        var (h, f, state) = await Start();
        try
        {
            var vm = new FirstRunViewModel(state, new FakeHost()); var done = false; vm.Completed += () => done = true; vm.Skip();
            done.ShouldBeTrue(); state.Current.SetupDone.ShouldBeFalse();
            await state.UpdateAsync(state.Current with { BackupFolder = "D:\\bk", SetupDone = true });
            var sv = new SettingsViewModel(state) { ShopName = "س" }; await sv.SaveCommand.ExecuteAsync(null);
            state.Current.BackupFolder.ShouldBe("D:\\bk"); state.Current.SetupDone.ShouldBeTrue();
        }
        finally { Cleanup(h, f); }
    }
}
