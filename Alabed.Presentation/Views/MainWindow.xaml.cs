using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Alabed.Presentation.Core;

namespace Alabed
{
    public partial class MainWindow : Window
    {
        public MainWindow()
        {
            InitializeComponent();
            // Item 3: the window never opens wider or taller than the screen it is on (1440 was wider than a 1366 laptop).
            var work = SystemParameters.WorkArea;
            Width = System.Math.Min(Width, System.Math.Max(MinWidth, work.Width - 40));
            Height = System.Math.Min(Height, System.Math.Max(MinHeight, work.Height - 40));
            PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && (DataContext as ShellViewModel) is { } sh && (sh.GoBackFromHelp() || sh.CancelCurrent())) e.Handled = true; };
            // Window-level keys come from the canonical table (design tokens v2 s7). Local keys (Enter/Esc/Insert) are skipped.
            foreach (var b in KeyBindingTable.All.Where(b => b.Global))
            {
                if (!Enum.TryParse<Key>(b.KeyName, out var key)) continue;
                var mods = (b.Modifiers.HasFlag(Mods.Alt) ? ModifierKeys.Alt : 0)
                         | (b.Modifiers.HasFlag(Mods.Ctrl) ? ModifierKeys.Control : 0)
                         | (b.Modifiers.HasFlag(Mods.Shift) ? ModifierKeys.Shift : 0);
                var id = b.ActionId;
                InputBindings.Add(new System.Windows.Input.KeyBinding(new RelayAction(() => (DataContext as ShellViewModel)?.Execute(id)), key, mods));
            }
        }

        private sealed class RelayAction(Action run) : ICommand
        {
            public event EventHandler? CanExecuteChanged { add { } remove { } }
            public bool CanExecute(object? p) => true;
            public void Execute(object? p) => run();
        }
    }

    public sealed class NotNullToVisibilityConverter : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, Type t, object p, System.Globalization.CultureInfo c) => value is null ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
        public object ConvertBack(object value, Type t, object p, System.Globalization.CultureInfo c) => throw new NotSupportedException();
    }

    public sealed class HasItemsConverter : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, Type t, object p, System.Globalization.CultureInfo c) => value is int n && n > 0;
        public object ConvertBack(object value, Type t, object p, System.Globalization.CultureInfo c) => throw new NotSupportedException();
    }

    /// <summary>Maps a screen view-model to its view. Built screens are added here as they land.</summary>
    public sealed class ScreenTemplateSelector : DataTemplateSelector
    {
        public DataTemplate? Placeholder { get; set; }
        public DataTemplate? Dashboard { get; set; }
        public DataTemplate? SalesInvoice { get; set; }
        public DataTemplate? Settings { get; set; }
        public DataTemplate? SalesReturn { get; set; }
        public DataTemplate? Expenses { get; set; }
        public DataTemplate? StockCount { get; set; }
        public DataTemplate? Income { get; set; }
        public DataTemplate? Purchase { get; set; }
        public DataTemplate? Hub { get; set; }
        public DataTemplate? StockTransfer { get; set; }
        public DataTemplate? TreasuryTransfer { get; set; }
        public DataTemplate? ItemImport { get; set; }
        public DataTemplate? Parties { get; set; }
        public DataTemplate? Voucher { get; set; }
        public DataTemplate? Cheques { get; set; }
        public DataTemplate? Reports { get; set; }
        public DataTemplate? Help { get; set; }
        public DataTemplate? ProductCard { get; set; }
        public DataTemplate? Restore { get; set; }
        public DataTemplate? PaymentMethods { get; set; }
        public DataTemplate? InvoiceHistory { get; set; }
        public override DataTemplate? SelectTemplate(object? item, DependencyObject container) => item switch
        {
            Alabed.Presentation.Core.Dashboard.DashboardViewModel => Dashboard,
            Alabed.Presentation.Core.Sales.SalesInvoiceViewModel => SalesInvoice,
            Alabed.Presentation.Core.Settings.SettingsViewModel => Settings,
            Alabed.Presentation.Core.Settings.PaymentMethodsViewModel => PaymentMethods,
            Alabed.Presentation.Core.Returns.PurchaseReturnViewModel => SalesReturn,
            Alabed.Presentation.Core.Returns.SalesReturnViewModel => SalesReturn,
            Alabed.Presentation.Core.Expenses.ExpensesViewModel => Expenses,
            Alabed.Presentation.Core.StockCount.StockCountViewModel => StockCount,
            Alabed.Presentation.Core.Income.IncomeViewModel => Income,
            Alabed.Presentation.Core.Purchases.PurchaseInvoiceViewModel => Purchase,
            Alabed.Presentation.Core.Hub.HubViewModel => Hub,
            Alabed.Presentation.Core.Transfers.StockTransferViewModel => StockTransfer,
            Alabed.Presentation.Core.Transfers.TreasuryTransferViewModel => TreasuryTransfer,
            Alabed.Presentation.Core.Import.ItemImportViewModel => ItemImport,
            Alabed.Presentation.Core.Parties.PartiesViewModel => Parties,
            Alabed.Presentation.Core.Vouchers.VoucherViewModel => Voucher,
            Alabed.Presentation.Core.Cheques.ChequesViewModel => Cheques,
            Alabed.Presentation.Core.Reports.ReportsViewModel => Reports,
            Alabed.Presentation.Core.Help.HelpViewModel => Help,
            Alabed.Presentation.Core.Products.ProductCardViewModel => ProductCard,
            Alabed.Presentation.Core.Restore.RestoreViewModel => Restore,
            Alabed.Presentation.Core.History.InvoiceHistoryViewModel => InvoiceHistory,
            _ => Placeholder,
        };
    }
}
