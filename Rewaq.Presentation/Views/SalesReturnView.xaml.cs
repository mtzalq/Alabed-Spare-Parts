// view for sales return
namespace Rewaq.Views
{
    public partial class SalesReturnView : System.Windows.Controls.UserControl
    {
        public SalesReturnView() => InitializeComponent();
        private void OnPickRow(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (DataContext is Rewaq.Presentation.Core.Returns.SalesReturnViewModel vm && (sender as System.Windows.Controls.DataGridRow)?.Item is Rewaq.Presentation.Core.Returns.InvoicePick pick)
                vm.PickCommand.Execute(pick);
        }
    }
}
