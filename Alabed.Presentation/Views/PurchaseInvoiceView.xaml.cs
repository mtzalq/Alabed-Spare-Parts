using System.Windows.Controls;
using Alabed.Presentation.Core.Purchases;

namespace Alabed.Views
{
    public partial class PurchaseInvoiceView : UserControl
    {
        public PurchaseInvoiceView()
        {
            InitializeComponent();
            Loaded += (_, _) => { if (DataContext is PurchaseInvoiceViewModel vm) _ = vm.OfferAutosaveRestoreAsync(); };
        }

        // Party-history dropdown (39725774): focus the list when it opens; Up/Down navigate natively, Enter opens the highlighted invoice, a click opens too.
        private void BriefPopup_Opened(object sender, System.EventArgs e) => BriefList.Focus();

        private async void BriefList_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (DataContext is not PurchaseInvoiceViewModel vm) return;
            if (e.Key == System.Windows.Input.Key.Enter) { e.Handled = true; await vm.OpenHighlightedBriefAsync(); }
            else if (e.Key == System.Windows.Input.Key.Escape) { e.Handled = true; vm.ToggleBriefCommand.Execute(null); }
        }

        private async void BriefList_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (DataContext is PurchaseInvoiceViewModel vm && BriefList.SelectedItem is SupplierBriefItem) await vm.OpenHighlightedBriefAsync();
        }

        // Owner flow (A): Up/Down move in the supplier suggestions, Enter picks; Enter on an unknown name asks to add him.
        private async void SupplierBox_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (DataContext is not PurchaseInvoiceViewModel vm) return;
            if (e.Key == System.Windows.Input.Key.Down) { vm.MoveSupplierHighlight(1); e.Handled = true; }
            else if (e.Key == System.Windows.Input.Key.Up) { vm.MoveSupplierHighlight(-1); e.Handled = true; }
            else if (e.Key == System.Windows.Input.Key.Enter)
            {
                e.Handled = true;
                await vm.CommitSupplierSearchAsync();
                if (vm.SupplierId is not null) FocusLater(ProductBox);   // D: supplier -> product
            }
        }

        private void SupplierList_PreviewMouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (DataContext is PurchaseInvoiceViewModel vm) _ = vm.CommitSupplierSearchAsync();
        }

        // C/D: Enter in the product box stages the item in the add row and lands on its الكمية field.
        private async void ProductBox_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key != System.Windows.Input.Key.Enter || DataContext is not PurchaseInvoiceViewModel vm) return;
            e.Handled = true;
            await vm.SubmitSearchAsync();
            if (vm.HasPendingAdd) FocusLater(AddQtyBox);
        }

        // C/D: Enter on الكمية goes to السعر; Enter on السعر adds the line and focus returns to the product box. Escape drops the staged product.
        private void AddQtyBox_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (DataContext is not PurchaseInvoiceViewModel vm) return;
            if (e.Key == System.Windows.Input.Key.Enter) { e.Handled = true; FocusLater(AddPriceBox); }
            else if (e.Key == System.Windows.Input.Key.Escape) { e.Handled = true; vm.CancelPendingAddCommand.Execute(null); FocusLater(ProductBox); }
        }

        private void AddPriceBox_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (DataContext is not PurchaseInvoiceViewModel vm) return;
            if (e.Key == System.Windows.Input.Key.Enter) { e.Handled = true; vm.CommitPendingAddCommand.Execute(null); FocusLater(ProductBox); }
            else if (e.Key == System.Windows.Input.Key.Escape) { e.Handled = true; vm.CancelPendingAddCommand.Execute(null); FocusLater(ProductBox); }
        }

        // D: Enter in the quantity cell goes to the price cell; Enter in the price cell goes back to the product box.
        private void LinesGrid_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key != System.Windows.Input.Key.Enter || DataContext is not PurchaseInvoiceViewModel) return;
            var col = LinesGrid.CurrentCell.Column;
            if (col is null) return;
            if (col == LinesGrid.Columns[3])          // الكمية -> سعر الشراء
            {
                e.Handled = true; LinesGrid.CommitEdit();
                LinesGrid.CurrentCell = new System.Windows.Controls.DataGridCellInfo(LinesGrid.CurrentCell.Item, LinesGrid.Columns[4]);
                LinesGrid.BeginEdit();
            }
            else if (col == LinesGrid.Columns[4])     // سعر الشراء -> product box for the next line
            {
                e.Handled = true; LinesGrid.CommitEdit();
                FocusLater(ProductBox);
            }
        }

        private void EditLastLineCell(int columnIndex)
            => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (LinesGrid.Items.Count == 0) return;
                var item = LinesGrid.Items[^1];
                LinesGrid.ScrollIntoView(item);
                LinesGrid.CurrentCell = new System.Windows.Controls.DataGridCellInfo(item, LinesGrid.Columns[columnIndex]);
                LinesGrid.Focus(); LinesGrid.BeginEdit();
            }), System.Windows.Threading.DispatcherPriority.Input);

        private void FocusLater(System.Windows.UIElement target)
            => Dispatcher.BeginInvoke(new Action(() => { if (target.IsVisible && target.IsEnabled) target.Focus(); }), System.Windows.Threading.DispatcherPriority.Input);

        private void OnDraftDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (DataContext is PurchaseInvoiceViewModel vm && (sender as ListBoxItem)?.DataContext is PurchaseDraftItem item) vm.OpenDraftCommand.Execute(item);
        }
    }
}
