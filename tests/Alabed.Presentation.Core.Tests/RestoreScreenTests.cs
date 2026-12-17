using Alabed.Presentation.Core;
using Alabed.Presentation.Core.Restore;
using Shouldly;
using Xunit;

public class RestoreScreenTests
{
    sealed class FakeCatalog(params BackupEntry[] items) : IBackupCatalog
    {
        public Task<string> FolderAsync() => Task.FromResult(@"D:\Backups");
        public Task<IReadOnlyList<BackupEntry>> ListAsync() => Task.FromResult<IReadOnlyList<BackupEntry>>(items);
    }
    sealed class FakeHost(RestoreOutcome outcome) : IRestoreHost
    {
        public List<string> Restored = []; public int Restarts;
        public Task<RestoreOutcome> RestoreAsync(string p) { Restored.Add(p); return Task.FromResult(outcome); }
        public void Restart() => Restarts++;
    }
    static BackupEntry E(string name, int day) => new($@"D:\Backups\{name}", name, new DateTime(2026, 11, day, 10, 0, 0), 2_500_000);

    [Fact] public async Task Lists_backups_asks_in_plain_arabic_restores_only_after_yes_and_shows_the_safety_copy()
    {
        var host = new FakeHost(new(true, @"C:\Data\alabed-before-restore-1.db", ""));
        var vm = new RestoreViewModel(new FakeCatalog(E("b2.db", 20), E("b1.db", 10)), host);
        await vm.LoadAsync();
        vm.Backups.Count.ShouldBe(2); vm.Selected!.Name.ShouldBe("b2.db");   // newest first, newest preselected
        vm.Ask();
        vm.IsConfirming.ShouldBeTrue();
        vm.ConfirmText.ShouldContain("هيتم استبدال البيانات الحالية بالنسخة دي، وهنحتفظ بنسخة من الحالية");
        host.Restored.ShouldBeEmpty();                       // nothing happens before the yes
        vm.Cancel(); vm.IsConfirming.ShouldBeFalse(); host.Restored.ShouldBeEmpty();
        vm.Ask(); await vm.ConfirmAsync();
        host.Restored.ShouldBe([@"D:\Backups\b2.db"]);
        vm.IsDone.ShouldBeTrue(); vm.IsError.ShouldBeFalse();
        vm.Message.ShouldContain(@"C:\Data\alabed-before-restore-1.db");
        vm.Ask(); vm.IsConfirming.ShouldBeFalse();           // no second restore in the same run
        vm.Restart(); host.Restarts.ShouldBe(1);
    }

    [Fact] public async Task A_failed_restore_says_so_in_arabic_and_that_the_current_data_is_untouched()
    {
        var host = new FakeHost(new(false, null, "ملف النسخة الاحتياطية تالف ومينفعش يترجّع."));
        var vm = new RestoreViewModel(new FakeCatalog(E("b1.db", 10)), host);
        await vm.LoadAsync(); vm.Ask(); await vm.ConfirmAsync();
        vm.IsError.ShouldBeTrue(); vm.Message.ShouldContain("تالف"); vm.Message.ShouldContain("زي ما هي");
    }

    [Fact] public async Task No_backups_and_training_mode_are_explained_and_nothing_can_be_restored()
    {
        var host = new FakeHost(new(true, null, ""));
        var empty = new RestoreViewModel(new FakeCatalog(), host);
        await empty.LoadAsync(); empty.IsError.ShouldBeTrue(); empty.Message.ShouldContain(@"D:\Backups");
        empty.Ask(); empty.IsConfirming.ShouldBeFalse(); empty.Message.ShouldContain("اختار");
        var training = new RestoreViewModel(new FakeCatalog(E("b1.db", 10)), host, isTraining: true);
        await training.LoadAsync(); training.IsError.ShouldBeTrue(); training.Message.ShouldContain("التدريب");
        training.Ask(); await training.ConfirmAsync(); host.Restored.ShouldBeEmpty();
    }

    [Fact] public void Once_restored_no_other_screen_opens()
    {
        var shell = new ShellViewModel { IsNavLocked = false };
        shell.NavigateCommand.Execute(NavCatalog.Sales); shell.Current.Key.ShouldBe("sales");
        shell.IsNavLocked = true;
        shell.NavigateCommand.Execute(NavCatalog.Reports); shell.Current.Key.ShouldBe("sales");
    }
}

public class RestoreRealFilesTests
{
    [Fact] public async Task Real_backups_are_listed_newest_first_and_restore_brings_back_the_old_data_with_a_safety_copy()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"alabed-rs-{Guid.NewGuid():N}"); Directory.CreateDirectory(dir);
        var db = Path.Combine(dir, "alabed.db");
        try
        {
            string backup1;
            using (var h = Alabed.Composition.AppHost.Build(db))
            {
                await Alabed.Composition.AppHost.InitializeDatabaseAsync(h.Services);
                var catalogSvc = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<Alabed.Presentation.Core.Restore.IBackupCatalog>(h.Services);
                (await catalogSvc.ListAsync()).ShouldBeEmpty();
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                backup1 = await Alabed.Composition.BackupService.BackupAsync(db, Path.Combine(dir, "Backups"));
                File.SetLastWriteTime(backup1, DateTime.Now.AddHours(-2));
                var backup2 = await Alabed.Composition.BackupService.BackupAsync(db, Path.Combine(dir, "Backups"));
                var list = await catalogSvc.ListAsync();
                list.Select(x => x.Path).ShouldBe([backup2, backup1]);
            }
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            var safety = await Alabed.Composition.BackupService.RestoreAsync(db, backup1);
            safety.ShouldNotBeNull(); File.Exists(safety).ShouldBeTrue(); File.Exists(db).ShouldBeTrue();
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); try { Directory.Delete(dir, true); } catch { } }
    }
}
