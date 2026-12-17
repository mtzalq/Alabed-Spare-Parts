using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Alabed.Presentation.Core.Sales;

namespace Alabed.Views
{
    public partial class SalesInvoiceView : UserControl
    {
        private SalesInvoiceViewModel? vm;

        public SalesInvoiceView()
        {
            InitializeComponent();
            DataContextChanged += (_, e) =>
            {
                if (vm is not null) { vm.PropertyChanged -= OnVmChanged; vm.Lines.CollectionChanged -= OnLinesChanged; vm.SoundRequested -= SoundService.Play; }
                vm = e.NewValue as SalesInvoiceViewModel;
                if (vm is not null) { vm.PropertyChanged += OnVmChanged; vm.Lines.CollectionChanged += OnLinesChanged; vm.SoundRequested += SoundService.Play; }
            };
            Loaded += (_, _) => { FocusLater(SearchBox); if (vm is not null) { _ = vm.LoadPaymentMethodsAsync(); _ = vm.OfferAutosaveRestoreAsync(); } };
        }

        // Party-history dropdown (39725774): focus the list when it opens; Up/Down navigate natively, Enter opens the highlighted invoice, a click opens too.
        private void BriefPopup_Opened(object sender, System.EventArgs e) => BriefList.Focus();

        private async void BriefList_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (vm is null) return;
            if (e.Key == System.Windows.Input.Key.Enter) { e.Handled = true; await vm.OpenHighlightedBriefAsync(); }
            else if (e.Key == System.Windows.Input.Key.Escape) { e.Handled = true; vm.ToggleBriefCommand.Execute(null); FocusLater(SearchBox); }
        }

        private async void BriefList_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (vm is not null && BriefList.SelectedItem is CustomerBriefItem) await vm.OpenHighlightedBriefAsync();
        }

        private void OnDraftDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (vm is not null && (sender as ListBoxItem)?.DataContext is DraftItem item) vm.OpenDraftCommand.Execute(item);
        }

        // Keyboard flow: a dialog takes focus when it opens, and focus goes back to the search box when it closes.
        // D: after a customer is picked focus goes to the product box; after a line is added it goes to that line's quantity cell.
        private void OnVmChanged(object? s, PropertyChangedEventArgs e)
        {
            if (vm is null) return;
            if (e.PropertyName == nameof(SalesInvoiceViewModel.QuickAdd))
                FocusLater(vm.QuickAdd is not null ? QuickName : SearchBox);
            else if (e.PropertyName == nameof(SalesInvoiceViewModel.VoidDialog))
                FocusLater(vm.VoidDialog is not null ? VoidReason : SearchBox);
            else if (e.PropertyName == nameof(SalesInvoiceViewModel.IsPickingCustomer) && !vm.IsPickingCustomer)
                FocusLater(SearchBox);
            else if (e.PropertyName == nameof(SalesInvoiceViewModel.HasPendingAdd))
                FocusLater(vm.HasPendingAdd ? AddQtyBox : SearchBox);   // C: product -> الكمية -> السعر -> back to the product box
        }

        private void OnLinesChanged(object? s, NotifyCollectionChangedEventArgs e)
        {
            // C: new lines no longer steal focus into the grid; the add row owns the keyboard flow. The grid stays directly editable.
        }

        // C/D: Enter on الكمية goes to السعر; Enter on السعر adds the line and focus returns to the product box. Escape drops the staged product.
        private void AddQtyBox_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (vm is null) return;
            if (e.Key == System.Windows.Input.Key.Enter) { e.Handled = true; FocusLater(AddPriceBox); }
            else if (e.Key == System.Windows.Input.Key.Escape) { e.Handled = true; vm.CancelPendingAddCommand.Execute(null); }
        }

        private void AddPriceBox_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (vm is null) return;
            if (e.Key == System.Windows.Input.Key.Enter) { e.Handled = true; vm.CommitPendingAddCommand.Execute(null); }
            else if (e.Key == System.Windows.Input.Key.Escape) { e.Handled = true; vm.CancelPendingAddCommand.Execute(null); }
        }

        // D: Enter in the customer search picks the top suggestion and moves on to the product box.
        private void CustomerSearchBox_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key != System.Windows.Input.Key.Enter || vm is null) return;
            e.Handled = true;
            if (vm.CustomerResults.Count > 0) vm.PickCustomerCommand.Execute(vm.CustomerResults[0]);
        }

        // D: Enter in the quantity cell goes to the price cell; Enter in the price cell goes back to the product box.
        private void LinesGrid_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key != System.Windows.Input.Key.Enter || vm is null) return;
            var col = LinesGrid.CurrentCell.Column;
            if (col is null) return;
            if (col == LinesGrid.Columns[4])          // الكمية -> السعر
            {
                e.Handled = true; LinesGrid.CommitEdit();
                LinesGrid.CurrentCell = new DataGridCellInfo(LinesGrid.CurrentCell.Item, LinesGrid.Columns[5]);
                LinesGrid.BeginEdit();
            }
            else if (col == LinesGrid.Columns[5])     // السعر -> product box for the next line
            {
                e.Handled = true; LinesGrid.CommitEdit();
                FocusLater(SearchBox);
            }
        }

        private void EditLastLineCell(int columnIndex)
            => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (LinesGrid.Items.Count == 0) return;
                var item = LinesGrid.Items[^1];
                LinesGrid.ScrollIntoView(item);
                LinesGrid.CurrentCell = new DataGridCellInfo(item, LinesGrid.Columns[columnIndex]);
                LinesGrid.Focus(); LinesGrid.BeginEdit();
            }), System.Windows.Threading.DispatcherPriority.Input);

        private void FocusLater(UIElement target)
            => Dispatcher.BeginInvoke(new Action(() => { if (target.IsVisible && target.IsEnabled) target.Focus(); }), System.Windows.Threading.DispatcherPriority.Input);
    }
}
