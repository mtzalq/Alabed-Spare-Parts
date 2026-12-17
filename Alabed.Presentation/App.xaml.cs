using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Alabed.Composition;
using Alabed.Presentation.Core;

namespace Alabed
{
    public partial class App : System.Windows.Application
    {
        private IHost? host;
        private string dbFile = "";
        private bool training;

        private Mutex? instanceMutex;

        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int cmd);

        // One copy at a time: a second launch just brings the first window forward (two copies on one database would fight over it).
        private bool TryTakeSingleInstance()
        {
            instanceMutex = new Mutex(true, @"Local\Alabed.SingleInstance", out var created);
            if (created) return true;
            instanceMutex.Dispose(); instanceMutex = null;
            var me = Process.GetCurrentProcess();
            foreach (var other in Process.GetProcessesByName(me.ProcessName))
            {
                if (other.Id == me.Id || other.MainWindowHandle == IntPtr.Zero) continue;
                ShowWindow(other.MainWindowHandle, 9); SetForegroundWindow(other.MainWindowHandle); break;
            }
            return false;
        }

        private void ReleaseSingleInstance()
        {
            try { instanceMutex?.ReleaseMutex(); } catch (ApplicationException) { }
            instanceMutex?.Dispose(); instanceMutex = null;
        }

        protected override async void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            Views.ScreenFocus.Register();
            if (!TryTakeSingleInstance()) { Shutdown(); return; }
            training = e.Args.Contains("--training");
            dbFile = training ? TrainingDatabase.DefaultPath : AppHost.DefaultDatabasePath;
            if (training && e.Args.Contains("--fresh-training"))
            {
                // Wipes only the separate training file. The real database and its settings are never touched (SYS-09).
                try { TrainingDatabase.Wipe(dbFile); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    MessageBox.Show("مقدرتش أمسح بيانات التدريب القديمة. ممكن تكون مفتوحة في برنامج تاني أو الملف مقفول.\nهنفتح بالبيانات الموجودة. اقفل أي برنامج فاتح الملف وافتح وضع التدريب من جديد لو عايز تبدأ من الصفر.",
                        "العابد لقطع الغيار", MessageBoxButton.OK, MessageBoxImage.Warning, MessageBoxResult.OK, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
                }
            }

            var firstLaunch = !File.Exists(dbFile);
            Views.SplashWindow? splash = null;
            if (firstLaunch) { splash = new Views.SplashWindow(); splash.Show(); }
            try
            {
                host = AppHost.Build(dbFile, sv => { sv.AddTransient<MainWindow>(); sv.AddSingleton<Alabed.Presentation.Core.Import.IItemsFilePicker, Alabed.WpfItemsFilePicker>(); sv.AddSingleton<Alabed.Presentation.Core.Reports.IReportSavePicker, Alabed.WpfReportSavePicker>(); sv.AddSingleton<Alabed.Presentation.Core.Common.IFileSavePicker, Alabed.WpfReportSavePicker>(); sv.AddSingleton<Alabed.Presentation.Core.Common.ITablePrinter>(p => (Alabed.Printing.Wpf.WpfPrintService)p.GetRequiredService<Alabed.Presentation.Core.Sales.IInvoicePrinter>()); sv.AddSingleton<Alabed.Presentation.Core.Restore.IRestoreHost>(new AppRestoreHost(this)); sv.AddSingleton<Alabed.Presentation.Core.Sales.IInvoicePrinter, Alabed.Printing.Wpf.WpfPrintService>(); sv.AddSingleton<Alabed.Presentation.Core.Vouchers.IVoucherPrinter>(p => new Alabed.Printing.Wpf.WpfVoucherPrinter((Alabed.Printing.Wpf.WpfPrintService)p.GetRequiredService<Alabed.Presentation.Core.Sales.IInvoicePrinter>())); sv.AddSingleton<Alabed.Presentation.Core.Transfers.ITransferPrinter>(p => new Alabed.Printing.Wpf.WpfTransferPrinter((Alabed.Printing.Wpf.WpfPrintService)p.GetRequiredService<Alabed.Presentation.Core.Sales.IInvoicePrinter>(), p.GetRequiredService<Alabed.Presentation.Core.Settings.PrintSettingsState>())); sv.AddSingleton<Alabed.Presentation.Core.Setup.IFirstRunHost>(p => (Alabed.Printing.Wpf.WpfPrintService)p.GetRequiredService<Alabed.Presentation.Core.Sales.IInvoicePrinter>()); sv.AddSingleton<Alabed.Presentation.Core.Help.IHelpPrinter>(p => (Alabed.Printing.Wpf.WpfPrintService)p.GetRequiredService<Alabed.Presentation.Core.Sales.IInvoicePrinter>()); }, training);
                await host.StartAsync();
                await AppHost.InitializeDatabaseAsync(host.Services);
            }
            catch (Exception ex)
            {
                splash?.Close();
                MessageBox.Show($"البرنامج مقدرش يفتح قاعدة البيانات.\nجرّب تقفل البرنامج وتفتحه تاني. لو المشكلة فضلت، ابعت التفاصيل دي لـ{Alabed.Presentation.Core.Setup.SupportContact.Name}:\n{ex.Message}",
                    "العابد لقطع الغيار", MessageBoxButton.OK, MessageBoxImage.Error, MessageBoxResult.OK, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
                Shutdown(1); return;
            }

            // SYS-13: first run walks the owner through shop details, paper, printer test and backup folder.
            var printSettings = host.Services.GetRequiredService<Alabed.Presentation.Core.Settings.PrintSettingsState>();
            var wizardRan = !training && !printSettings.Current.SetupDone;
            if (wizardRan)
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;   // the wizard closing must not end the app
                splash?.Close(); splash = null;
                var wizard = new Alabed.Presentation.Core.Setup.FirstRunViewModel(printSettings, host.Services.GetRequiredService<Alabed.Presentation.Core.Setup.IFirstRunHost>());
                new Views.FirstRunWindow { DataContext = wizard }.ShowDialog();
            }

            var shell = host.Services.GetRequiredService<ShellViewModel>();
            shellRef = shell;
            shell.LogoutRequested = () => { _ = FlushConfirmThenAsync(shell, () => CloseWithBackupAsync()); };
            shell.TrainingRequested += a => { _ = FlushConfirmThenAsync(shell, () => { OnTrainingRequested(a); return Task.CompletedTask; }); };
            var win = host.Services.GetRequiredService<MainWindow>();
            win.DataContext = shell;
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            win.Closing += (_, ev) => { ev.Cancel = true; _ = FlushConfirmThenAsync(shell, () => { win.Hide(); return CloseWithBackupAsync(); }); };
            shell.HasWarehouseUpgradeNotice = await host.Services.GetRequiredService<WarehouseUpgradeNotice>().TakeAsync();
            shell.TrainingSeedBlocked = host.Services.GetRequiredService<TrainingSeedState>().BlockedByMissingMain;
            win.Show();
            splash?.Close();
            // DEF-108: a new real shop starts empty. Offer the items import once, right after the wizard.
            if (wizardRan)
            {
                try
                {
                    if (await Alabed.Presentation.Core.Setup.FirstRunImportOffer.ShouldOfferAsync(true, host.Services.GetRequiredService<Alabed.Presentation.Core.Import.IItemImportGateway>())
                        && MessageBox.Show(win, Alabed.Presentation.Core.Setup.FirstRunImportOffer.Question,
                            "العابد لقطع الغيار", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign) == MessageBoxResult.Yes)
                        shell.OpenScreen(NavCatalog.ItemImport);
                }
                catch (Exception) { /* the import stays available from the inventory tab */ }
            }
        }

        // Switching restarts the app on the other database file. The close-time backup runs in OnExit as usual.
        private void OnTrainingRequested(TrainingAction action)
        {
            var args = action switch
            {
                TrainingAction.Enter => "--training",
                TrainingAction.Fresh => "--training --fresh-training",
                _ => "",
            };
            var exe = Environment.ProcessPath;
            ReleaseSingleInstance();   // the new copy must be able to start while this one finishes its backup
            if (exe is not null) Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false });
            _ = CloseWithBackupAsync();
        }

        // Normal exit: pending autosaves flush first (awaited). If the flush fails, the app stays open by default:
        // Yes = try saving again, No = close without saving (explicit), Cancel = go back to the app (the default).
        // The previous valid snapshot is never touched by a failed write, so "close without saving" loses only the
        // last edits, never earlier recoverable work.
        private static async Task FlushConfirmThenAsync(ShellViewModel shell, Func<Task> close)
        {
            var proceed = await Alabed.Presentation.Core.Common.ExitFlushLoop.RunAsync(
                async () => (await shell.FlushAutosavesAsync()).Count > 0,
                () =>
                {
                    var r = MessageBox.Show("الحفظ التلقائي مكملش. شغلك القديم محفوظ، بس ممكن آخر تعديلات تضيع لو قفلت دلوقتي.\n\nنعم = حاول الحفظ تاني\nلا = اقفل من غير حفظ آخر تعديلات\nإلغاء = ارجع للبرنامج",
                        "العابد لقطع الغيار", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
                    return r == MessageBoxResult.Yes ? Alabed.Presentation.Core.Common.ExitChoice.Retry
                         : r == MessageBoxResult.No ? Alabed.Presentation.Core.Common.ExitChoice.CloseWithoutSaving
                         : Alabed.Presentation.Core.Common.ExitChoice.StayOpen;
                });
            if (!proceed) return;   // default: stay open
            if (!ConfirmLoseDraft(shell)) return;
            await close();
        }

        // An unposted invoice is autosaved and comes back on the next open, but it is still not posted: say so honestly.
        private static bool ConfirmLoseDraft(ShellViewModel shell)
            => !shell.HasUnfinishedInvoice || MessageBox.Show("في فاتورة لسه متترحلتش. شغلها محفوظ وهيرجع زي ما هو لما تفتح تاني.\nتقفل؟",
                "العابد لقطع الغيار", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign) == MessageBoxResult.Yes;

        private ShellViewModel? shellRef;

        // Restore (SYS-08): the database must be closed first. After this the app only offers "open again".
        internal async Task<Alabed.Presentation.Core.Restore.RestoreOutcome> RestoreCoreAsync(string backupPath)
        {
            try
            {
                if (host is not null) { await host.StopAsync(); host.Dispose(); host = null; }
                if (shellRef is not null) shellRef.IsNavLocked = true;
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                var safety = await BackupService.RestoreAsync(dbFile, backupPath);
                return new(true, safety, "");
            }
            catch (Exception ex)
            {
                // RestoreAsync swaps files only after the backup is proven good, so a failure leaves the current data as it was.
                var arabic = ex.Message.Any(c => c is >= '\u0600' and <= '\u06FF') ? ex.Message : "مقدرتش أرجّع النسخة دي. جرّب نسخة تانية.";
                return new(false, null, arabic);
            }
        }

        internal void RestartAfterRestore()
        {
            var exe = Environment.ProcessPath;
            ReleaseSingleInstance();
            if (exe is not null) Process.Start(new ProcessStartInfo(exe, training ? "--training" : "") { UseShellExecute = false });
            _ = CloseWithBackupAsync();
        }

        private sealed class AppRestoreHost(App app) : Alabed.Presentation.Core.Restore.IRestoreHost
        {
            public Task<Alabed.Presentation.Core.Restore.RestoreOutcome> RestoreAsync(string backupPath) => app.RestoreCoreAsync(backupPath);
            public void Restart() => app.RestartAfterRestore();
        }

        private bool closing;

        // SYS-08: backup on close. Closing is intercepted so a failure can warn without blocking: "close anyway" always works.
        private async Task CloseWithBackupAsync()
        {
            if (closing) return;
            closing = true;
            try
            {
                var backupFolder = host?.Services.GetService<Alabed.Presentation.Core.Settings.PrintSettingsState>()?.Current.BackupFolder;
                if (host is not null) { await host.StopAsync(); host.Dispose(); host = null; }
                if (!training)
                {
                    try
                    {
                        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                        await BackupService.BackupAsync(dbFile, string.IsNullOrWhiteSpace(backupFolder) ? Path.Combine(Path.GetDirectoryName(dbFile)!, "Backups") : backupFolder);
                    }
                    catch (Exception)
                    {
                        closing = false;
                        new Views.BackupWarningWindow(() => _ = CloseWithBackupAsync(), Shutdown).Show();
                        return;
                    }
                }
            }
            catch (Exception) { }
            Shutdown();
        }
    }
}
