using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Infrastructure.Persistence;
using Alabed.Presentation.Core;

namespace Alabed.Composition;

/// <summary>Composition root without any WPF reference, so a plain test can build it and resolve every service.</summary>
public static class AppHost
{
    /// <summary>Trial runtime: one SQLite file per user (PO-24), under %LocalAppData%\Alabed.</summary>
    public static string DefaultDatabasePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Alabed", "alabed-trial.db");

    public static IHost Build(string? sqliteFile = null, Action<IServiceCollection>? extra = null, bool training = false) =>
        Host.CreateDefaultBuilder().UseDefaultServiceProvider(o => { o.ValidateScopes = true; o.ValidateOnBuild = true; }).ConfigureServices(s =>
        {
            var file = sqliteFile ?? DefaultDatabasePath;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
            s.AddDbContext<AlabedDbContext>(o => o.UseSqlite($"Data Source={file}"));
            s.AddScoped<ICatalogRepository, CatalogRepository>();
            s.AddScoped<ISalesInvoiceRepository, SalesInvoiceRepository>();
            s.AddScoped<IPurchaseInvoiceRepository, PurchaseInvoiceRepository>();
            s.AddScoped<IStockRepository, StockRepository>();
            s.AddScoped<IDocumentSequenceRepository, DocumentSequenceRepository>();
            s.AddScoped<IPartyPaymentRepository, PartyPaymentRepository>();
            s.AddScoped<ISettingsRepository, SettingsRepository>();
            s.AddScoped<IAuditLogRepository, AuditLogRepository>();
            s.AddScoped<ISalesReturnRepository, SalesReturnRepository>();
            s.AddScoped<IPurchaseReturnRepository, PurchaseReturnRepository>();
            s.AddScoped<IExpenseRepository, ExpenseRepository>();
            s.AddScoped<IExpenseCategoryRepository, ExpenseCategoryRepository>();
            s.AddScoped<IChequeRepository, ChequeRepository>();
            s.AddScoped<IStockCountRepository, StockCountRepository>();
            s.AddScoped<IStockTransferRepository, StockTransferRepository>();
            s.AddScoped<ITreasuryTransferRepository, TreasuryTransferRepository>();
            s.AddScoped<IInstallmentRepository, InstallmentRepository>();
            s.AddScoped<IIncomeVoucherRepository, IncomeVoucherRepository>();
            s.AddScoped<IUnitOfWork, UnitOfWork>();
            s.AddScoped<IInvoiceRevisionRepository, InvoiceRevisionRepository>();
            s.AddScoped<IPostedEditGate, PostedEditGate>();
            s.AddSingleton<ISystemClock, SystemClock>();
            s.AddScoped<BusinessDateService>();
            s.AddSingleton<ScreenBusinessClock>();
            s.AddSingleton<Func<DateTime>>(sp => sp.GetRequiredService<ScreenBusinessClock>().Now);
            s.AddScoped<CatalogService>();
            s.AddScoped<SalesInvoiceService>();
            s.AddScoped<Alabed.Application.Services.SalesInvoiceEditService>();
            s.AddScoped<Alabed.Application.Services.PurchaseInvoiceEditService>();
            s.AddScoped<Alabed.Application.Services.SalesReturnService>();
            s.AddScoped<Alabed.Application.Services.PurchaseReturnService>();
            s.AddScoped<PurchaseInvoiceService>();
            s.AddScoped<PaymentService>();
            s.AddScoped<InvoiceBalances>();   // Stage 6 (D3): the one answer to "what is still owed on this invoice".
            s.AddScoped<PartyLedgerService>();
            s.AddScoped<InventoryService>();
            s.AddScoped<NegativeStockService>();
            s.AddScoped<SettingsService>();
            s.AddScoped<ExpenseService>();
            s.AddScoped<TreasuryJournalService>();
            s.AddScoped<ChequeService>();
            s.AddScoped<ReportsService>();
            s.AddScoped<StockCountService>();
            s.AddScoped<IncomeVoucherService>();
            s.AddScoped<DashboardService>();
            s.AddScoped<WarehouseTransferService>();
            s.AddScoped<TreasuryTransferService>();
            s.AddScoped<InstallmentService>();
            s.AddSingleton(new AppMode(training));
            s.AddSingleton<Alabed.Presentation.Core.Settings.IPrintSettingsStore, PrintSettingsStore>();
            s.AddSingleton<Alabed.Presentation.Core.Settings.PrintSettingsState>();
            s.AddSingleton(sp => { var shell = new ShellViewModel(item => item.Key switch
                {
                    "sales" => sp.GetRequiredService<Alabed.Presentation.Core.Sales.SalesInvoiceViewModel>(),
                    "sales-return" => sp.GetRequiredService<Alabed.Presentation.Core.Returns.SalesReturnViewModel>(),
                    "purchase-return" => sp.GetRequiredService<Alabed.Presentation.Core.Returns.PurchaseReturnViewModel>(),
                    "items-import" => sp.GetRequiredService<Alabed.Presentation.Core.Import.ItemImportViewModel>(),
                    "receipt-voucher" => new Alabed.Presentation.Core.Vouchers.VoucherViewModel(sp.GetRequiredService<Alabed.Presentation.Core.Vouchers.IVouchersGateway>(), Alabed.Domain.Common.PaymentDirection.Receipt, sp.GetRequiredService<Func<DateTime>>()) { Printer = sp.GetService<Alabed.Presentation.Core.Vouchers.IVoucherPrinter>(), Settings = sp.GetRequiredService<Alabed.Presentation.Core.Settings.PrintSettingsState>() },
                    "payment-voucher" => new Alabed.Presentation.Core.Vouchers.VoucherViewModel(sp.GetRequiredService<Alabed.Presentation.Core.Vouchers.IVouchersGateway>(), Alabed.Domain.Common.PaymentDirection.Disbursement, sp.GetRequiredService<Func<DateTime>>()) { Printer = sp.GetService<Alabed.Presentation.Core.Vouchers.IVoucherPrinter>(), Settings = sp.GetRequiredService<Alabed.Presentation.Core.Settings.PrintSettingsState>() },
                    "expenses" => sp.GetRequiredService<Alabed.Presentation.Core.Expenses.ExpensesViewModel>(),
                    "home" => sp.GetRequiredService<Alabed.Presentation.Core.Dashboard.DashboardViewModel>(),
                    "parties" => sp.GetRequiredService<Alabed.Presentation.Core.Parties.PartiesViewModel>(),
                    "purchases" => sp.GetRequiredService<Alabed.Presentation.Core.Purchases.PurchaseInvoiceViewModel>(),
                    "inventory" => new Alabed.Presentation.Core.Hub.HubViewModel("المخزون", "اختار اللي عايز تفتحه", [new("جرد المخزون", "عدّ الكميات واعتمد الجرد", Alabed.Presentation.Core.NavCatalog.StockCount), new("الأصناف", "صنف جديد، تعديل، وحركة الصنف", Alabed.Presentation.Core.NavCatalog.ProductCard), new("استيراد أصناف", "ضيف أسماء أصناف من ملف txt أو csv أو xlsx", Alabed.Presentation.Core.NavCatalog.ItemImport), new("تحويل بين المخازن", "حرّك أصناف من مخزن لمخزن", Alabed.Presentation.Core.NavCatalog.StockTransfer, () => sp.GetRequiredService<Alabed.Presentation.Core.Settings.IInventorySettings>().IsTrackingAsync())]),
                    "accounts" => new Alabed.Presentation.Core.Hub.HubViewModel("الحسابات", "اختار اللي عايز تفتحه", [new("العملاء والموردين", "إضافة وتعديل وأرصدة أول المدة", Alabed.Presentation.Core.NavCatalog.Parties), new("المصروفات", "تسجيل ومراجعة المصروفات", Alabed.Presentation.Core.NavCatalog.Expenses), new("إيرادات أخرى", "إيراد غير المبيعات", Alabed.Presentation.Core.NavCatalog.Income), new("الشيكات", "شيكات واردة وصادرة", Alabed.Presentation.Core.NavCatalog.Cheques), new("تحويل بين الخزن والبنوك", "حرّك فلوس من خزينة أو حساب لتاني", Alabed.Presentation.Core.NavCatalog.TreasuryTransfer), new("الخزينة", "حركة الخزينة اليومية من التقارير", Alabed.Presentation.Core.NavCatalog.Treasury)]),
                    "stock-transfer" => sp.GetRequiredService<Alabed.Presentation.Core.Transfers.StockTransferViewModel>(),
                    "treasury-transfer" => sp.GetRequiredService<Alabed.Presentation.Core.Transfers.TreasuryTransferViewModel>(),
                    "income" => sp.GetRequiredService<Alabed.Presentation.Core.Income.IncomeViewModel>(),
                    "stock-count" => sp.GetRequiredService<Alabed.Presentation.Core.StockCount.StockCountViewModel>(),
                    "cheques" => sp.GetRequiredService<Alabed.Presentation.Core.Cheques.ChequesViewModel>(),
                    "payment-methods" => sp.GetRequiredService<Alabed.Presentation.Core.Settings.PaymentMethodsViewModel>(),
                    "reports" => sp.GetRequiredService<Alabed.Presentation.Core.Reports.ReportsViewModel>(),
                    "sales-history" => new Alabed.Presentation.Core.History.InvoiceHistoryViewModel(Alabed.Presentation.Core.History.InvoiceHistoryKind.Sales, sp.GetRequiredService<Alabed.Presentation.Core.History.IInvoiceHistoryGateway>(), sp.GetService<Alabed.Presentation.Core.Common.IFileSavePicker>(), sp.GetService<Alabed.Presentation.Core.Common.ITablePrinter>(), sp.GetRequiredService<Func<DateTime>>()) { Printer = sp.GetService<Alabed.Presentation.Core.Sales.IInvoicePrinter>(), OpenEdit = id => sp.GetRequiredService<ShellViewModel>().OpenSalesEditAsync(id) },
                    "purchase-history" => new Alabed.Presentation.Core.History.InvoiceHistoryViewModel(Alabed.Presentation.Core.History.InvoiceHistoryKind.Purchases, sp.GetRequiredService<Alabed.Presentation.Core.History.IInvoiceHistoryGateway>(), sp.GetService<Alabed.Presentation.Core.Common.IFileSavePicker>(), sp.GetService<Alabed.Presentation.Core.Common.ITablePrinter>(), sp.GetRequiredService<Func<DateTime>>()) { Printer = sp.GetService<Alabed.Presentation.Core.Sales.IInvoicePrinter>(), OpenEdit = id => sp.GetRequiredService<ShellViewModel>().OpenPurchaseEditAsync(id) },
                    "help" => new Alabed.Presentation.Core.Help.HelpViewModel(sp.GetService<Alabed.Presentation.Core.Help.IHelpPrinter>(), () => sp.GetRequiredService<Alabed.Presentation.Core.Settings.PrintSettingsState>().Current.ShopName),
                    "product-card" => sp.GetRequiredService<Alabed.Presentation.Core.Products.ProductCardViewModel>(),
                    "settings" => new Alabed.Presentation.Core.Settings.SettingsViewModel(sp.GetRequiredService<Alabed.Presentation.Core.Settings.PrintSettingsState>()) { OpenRestoreRequested = () => sp.GetRequiredService<ShellViewModel>().NavigateCommand.Execute(NavCatalog.Restore) },
                    "restore" => new Alabed.Presentation.Core.Restore.RestoreViewModel(sp.GetRequiredService<Alabed.Presentation.Core.Restore.IBackupCatalog>(), sp.GetRequiredService<Alabed.Presentation.Core.Restore.IRestoreHost>(), sp.GetRequiredService<AppMode>().IsTraining),
                    _ => new PlaceholderViewModel(item),
                }) { IsTrainingMode = sp.GetRequiredService<AppMode>().IsTraining };
                var st = sp.GetRequiredService<Alabed.Presentation.Core.Settings.PrintSettingsState>();
                shell.ShopName = st.Current.ShopName; st.Changed += () => shell.ShopName = st.Current.ShopName;
                return shell; });
            s.AddSingleton<Alabed.Presentation.Core.Restore.IBackupCatalog, BackupCatalog>();
            s.AddSingleton<Alabed.Presentation.Core.Common.IAutosaveStore>(_ => training
                ? new FileAutosaveStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Alabed", "autosave-training"))
                : new FileAutosaveStore());   // training work never contaminates the real shop's recovery snapshots
            s.AddSingleton<Alabed.Presentation.Core.Sales.ISalesInvoiceGateway, ScopedSalesInvoiceGateway>();
            s.AddSingleton<Alabed.Presentation.Core.Returns.ISalesReturnGateway, ScopedSalesReturnGateway>();
            s.AddSingleton<Alabed.Presentation.Core.Expenses.IExpensesGateway, ScopedExpensesGateway>();
            s.AddSingleton<Alabed.Presentation.Core.Vouchers.IVouchersGateway, ScopedVouchersGateway>();
            s.AddSingleton<Alabed.Presentation.Core.Settings.IPaymentMethodsGateway, ScopedPaymentMethodsGateway>();
            s.AddTransient<Alabed.Presentation.Core.Settings.PaymentMethodsViewModel>();
            s.AddSingleton<Alabed.Presentation.Core.Cheques.IChequesGateway, ScopedChequesGateway>();
            s.AddSingleton<Alabed.Presentation.Core.Products.IProductCardGateway, ProductCardGateway>();
            s.AddTransient<Alabed.Presentation.Core.Products.ProductCardViewModel>(sp => new(sp.GetRequiredService<Alabed.Presentation.Core.Products.IProductCardGateway>()));
            s.AddSingleton<Alabed.Presentation.Core.Reports.IReportsGateway, ScopedReportsGateway>();
            s.AddSingleton<Alabed.Presentation.Core.History.IInvoiceHistoryGateway, ScopedInvoiceHistoryGateway>();
            s.AddTransient<Alabed.Presentation.Core.Reports.ReportsViewModel>(sp => new(sp.GetRequiredService<Alabed.Presentation.Core.Reports.IReportsGateway>(), sp.GetRequiredService<Func<DateTime>>(), sp.GetService<Alabed.Presentation.Core.Reports.IReportSavePicker>()));
            s.AddTransient<Alabed.Presentation.Core.Cheques.ChequesViewModel>(sp => new(sp.GetRequiredService<Alabed.Presentation.Core.Cheques.IChequesGateway>(), sp.GetRequiredService<Func<DateTime>>()));
            s.AddTransient<Alabed.Presentation.Core.Expenses.ExpensesViewModel>(sp => new(sp.GetRequiredService<Alabed.Presentation.Core.Expenses.IExpensesGateway>(), sp.GetRequiredService<Func<DateTime>>()));
            s.AddTransient<Alabed.Presentation.Core.Returns.SalesReturnViewModel>(sp => new(sp.GetRequiredService<Alabed.Presentation.Core.Returns.ISalesReturnGateway>(), sp.GetRequiredService<Func<DateTime>>()) { Warehouse = { Gateway = sp.GetRequiredService<Alabed.Presentation.Core.Transfers.IStockTransferGateway>() } });
            // STUB until the backend adds SearchProductsAsync: empty index (no fake items in the real app).
            s.AddSingleton<Alabed.Presentation.Core.Sales.IProductSearch, RepositoryProductSearch>();
            s.AddSingleton<Alabed.Presentation.Core.StockCount.IStockCountGateway, ScopedStockCountGateway>();
            s.AddSingleton<Alabed.Presentation.Core.Settings.IInventorySettings, ScopedInventorySettings>();
            s.AddSingleton<Alabed.Presentation.Core.Income.IIncomeGateway, ScopedIncomeGateway>();
            s.AddSingleton<Alabed.Presentation.Core.Import.IItemImportGateway, ScopedItemImportGateway>();
            s.AddTransient<Alabed.Presentation.Core.Import.ItemImportViewModel>(sp => new(sp.GetRequiredService<Alabed.Presentation.Core.Import.IItemImportGateway>(), sp.GetService<Alabed.Presentation.Core.Import.IItemsFilePicker>()));
            s.AddSingleton<Alabed.Presentation.Core.Transfers.ITreasuryTransferGateway, ScopedTreasuryTransferGateway>();
            s.AddSingleton<Alabed.Presentation.Core.Transfers.IStockTransferGateway, ScopedStockTransferGateway>();
            s.AddTransient<Alabed.Presentation.Core.Transfers.TreasuryTransferViewModel>(sp => new(sp.GetRequiredService<Alabed.Presentation.Core.Transfers.ITreasuryTransferGateway>(), sp.GetRequiredService<Func<DateTime>>()));
            s.AddTransient<Alabed.Presentation.Core.Transfers.StockTransferViewModel>(sp => new(sp.GetRequiredService<Alabed.Presentation.Core.Transfers.IStockTransferGateway>(), sp.GetRequiredService<Alabed.Presentation.Core.Sales.IProductSearch>(), sp.GetRequiredService<Func<DateTime>>()) { Printer = sp.GetService<Alabed.Presentation.Core.Transfers.ITransferPrinter>() });
            s.AddSingleton<TrainingSeedState>();
            s.AddSingleton<WarehouseUpgradeNotice>();
            s.AddSingleton<ScopedPurchaseReturnGateway>();
            s.AddTransient<Alabed.Presentation.Core.Returns.PurchaseReturnViewModel>(sp => new(sp.GetRequiredService<ScopedPurchaseReturnGateway>(), sp.GetRequiredService<Func<DateTime>>()) { Warehouse = { Gateway = sp.GetRequiredService<Alabed.Presentation.Core.Transfers.IStockTransferGateway>() } });
            s.AddSingleton<Alabed.Presentation.Core.Parties.IPartiesGateway, ScopedPartiesGateway>();
            s.AddSingleton<Alabed.Presentation.Core.Purchases.IPurchaseInvoiceGateway, ScopedPurchaseInvoiceGateway>();
            s.AddTransient<Alabed.Presentation.Core.Purchases.PurchaseInvoiceViewModel>(sp => { var vm = new Alabed.Presentation.Core.Purchases.PurchaseInvoiceViewModel(sp.GetRequiredService<Alabed.Presentation.Core.Purchases.IPurchaseInvoiceGateway>(), sp.GetRequiredService<Alabed.Presentation.Core.Sales.IProductSearch>(), sp.GetRequiredService<Alabed.Presentation.Core.Parties.IPartiesGateway>(), sp.GetRequiredService<Func<DateTime>>()); vm.Warehouse.Gateway = sp.GetRequiredService<Alabed.Presentation.Core.Transfers.IStockTransferGateway>(); vm.OpenHistory = () => sp.GetRequiredService<ShellViewModel>().OpenScreen(NavCatalog.PurchaseHistory); vm.Printer = sp.GetService<Alabed.Presentation.Core.Sales.IInvoicePrinter>(); vm.AutosaveStore = sp.GetService<Alabed.Presentation.Core.Common.IAutosaveStore>(); return vm; });
            s.AddTransient<Alabed.Presentation.Core.Parties.PartiesViewModel>(sp => new(sp.GetRequiredService<Alabed.Presentation.Core.Parties.IPartiesGateway>(), sp.GetRequiredService<Func<DateTime>>()));
            s.AddSingleton<Alabed.Presentation.Core.Dashboard.IDashboardGateway, ScopedDashboardGateway>();
            s.AddSingleton<Alabed.Presentation.Core.Dashboard.IProfitCardGateway, ScopedProfitCardGateway>();
            s.AddTransient<Alabed.Presentation.Core.Dashboard.DashboardViewModel>(sp => new(sp.GetRequiredService<Alabed.Presentation.Core.Dashboard.IDashboardGateway>(), sp.GetRequiredService<Alabed.Presentation.Core.Dashboard.IProfitCardGateway>()));
            s.AddTransient<Alabed.Presentation.Core.Income.IncomeViewModel>(sp => new(sp.GetRequiredService<Alabed.Presentation.Core.Income.IIncomeGateway>(), sp.GetRequiredService<Func<DateTime>>()));
            s.AddTransient<Alabed.Presentation.Core.StockCount.StockCountViewModel>(sp => new(sp.GetRequiredService<Alabed.Presentation.Core.StockCount.IStockCountGateway>(), sp.GetRequiredService<Alabed.Presentation.Core.Sales.IProductSearch>(), sp.GetRequiredService<Func<DateTime>>()) { Warehouse = { Gateway = sp.GetRequiredService<Alabed.Presentation.Core.Transfers.IStockTransferGateway>() } });
            s.AddSingleton<Alabed.Presentation.Core.Sales.IQuickAddGateway, QuickAddGateway>();
            s.AddTransient(sp => { var vm = ActivatorUtilities.CreateInstance<Alabed.Presentation.Core.Sales.SalesInvoiceViewModel>(sp); vm.IsTrainingMode = sp.GetRequiredService<AppMode>().IsTraining; vm.Printer = sp.GetService<Alabed.Presentation.Core.Sales.IInvoicePrinter>(); vm.Settings = sp.GetRequiredService<Alabed.Presentation.Core.Settings.PrintSettingsState>(); vm.OpenReturn = n => sp.GetRequiredService<ShellViewModel>().OpenSalesReturnAsync(n); vm.Warehouse.Gateway = sp.GetRequiredService<Alabed.Presentation.Core.Transfers.IStockTransferGateway>(); vm.OpenHistory = () => sp.GetRequiredService<ShellViewModel>().OpenScreen(NavCatalog.SalesHistory); vm.AutosaveStore = sp.GetService<Alabed.Presentation.Core.Common.IAutosaveStore>(); return vm; });
            extra?.Invoke(s);
        }).Build();

    /// <summary>
    /// Creates the schema (slice 1 has no migrations), applies the PO-20 SQLite trigger,
    /// and - when the trial item-names file is present - seeds the demo dataset on first
    /// launch (seed design v4: TrialMode + empty DB only, never re-seeds).
    /// </summary>
    public static async Task InitializeDatabaseAsync(IServiceProvider services, string? trialItemNamesFile = null)
    {
        services.GetRequiredService<TrainingSeedState>().BlockedByMissingMain = false;
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AlabedDbContext>();

        // Startup safety: a corrupted or locked database gets a clear Arabic message and is
        // never overwritten - EF's EnsureCreated would otherwise hit an opaque SQLite error.
        var dataSource = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder(
            db.Database.GetConnectionString()).DataSource;
        if (!string.IsNullOrEmpty(dataSource) && dataSource != ":memory:")
        {
            var check = await DatabaseStartupGuard.InspectAsync(dataSource);
            if (!check.CanProceed)
                throw new InvalidOperationException(check.ArabicMessage);
        }

        await db.Database.EnsureCreatedAsync();
        // WAL: better crash atomicity for mid-post power loss and live reads during writes.
        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
        await PostedDocumentGuards.ApplySqliteAsync(db);
        // Versioned upgrade ladder: every step above the database's PRAGMA user_version, in
        // order, each idempotent. Stamps user_version to the applied prefix (reviewer #23).
        await SchemaUpgrades.UpgradeToCurrentAsync(db);

        services.GetRequiredService<ScreenBusinessClock>().Configure(await scope.ServiceProvider.GetRequiredService<BusinessDateService>().ZoneAsync());

        // Starter rows on every fresh database (idempotent, runs once): "نقدي", the four
        // EXP-01 expense categories, the walk-in cash customer, main warehouse if tracking is on.
        await AlabedDbSeeder.SeedStarterAsync(db);

        var namesFile = trialItemNamesFile
            ?? Path.Combine(AppContext.BaseDirectory, "sample-items.txt");
        // Demo data only where it belongs: training mode, or an explicit caller-supplied item
        // file. A fresh real/owner database never gets demo parties/items/invoices (tester
        // defect: AppHost pre-seeded every real DB, ~11 s per database).
        var mode = services.GetRequiredService<Alabed.Presentation.Core.AppMode>();
        var demoRequested = trialItemNamesFile is not null || mode.IsTraining;
        if (demoRequested && File.Exists(namesFile))
        {
            var names = await File.ReadAllLinesAsync(namesFile);
            var seeded = await AlabedDbSeeder.SeedTrialAsync(db, names.Skip(1).ToList(), await scope.ServiceProvider.GetRequiredService<BusinessDateService>().TodayAsync());
            services.GetRequiredService<TrainingSeedState>().BlockedByMissingMain = !seeded
                && !await AlabedDbSeeder.IsSeededAsync(db) && !await db.Products.AnyAsync()
                && await db.Warehouses.AnyAsync() && !await db.Warehouses.AnyAsync(w => w.IsMain && w.IsActive);
        }
        await EnsureStarterListsAsync(scope.ServiceProvider);
        var printState = services.GetRequiredService<Alabed.Presentation.Core.Settings.PrintSettingsState>();
        await printState.LoadAsync();
        // Dec 2026: the app was renamed; a database still holding the old default shop name gets the new one once.
        StartupLog.Write(await Alabed.Presentation.Core.Settings.ShopNameUpgrade.RunAsync(printState));
    }

    /// <summary>
    /// A fresh database must not leave the expense and refund screens empty: one cash payment method (the treasury)
    /// and the starter expense categories from EXP-01. Only when the lists are empty; never touches what the owner edited.
    /// </summary>
    private static async Task EnsureStarterListsAsync(IServiceProvider sp)
    {
        var catalog = sp.GetRequiredService<Alabed.Application.Abstractions.ICatalogRepository>();
        if ((await catalog.ListPaymentMethodsAsync()).Count == 0)
            await sp.GetRequiredService<Alabed.Application.Services.CatalogService>().CreatePaymentMethodAsync("نقدي");
        var expenses = sp.GetRequiredService<Alabed.Application.Services.ExpenseService>();
        if ((await expenses.ListCategoriesAsync()).Count == 0)
            foreach (var name in new[] { "إيجار", "كهرباء", "نقل", "رواتب" }) await expenses.AddCategoryAsync(name);
    }
}
