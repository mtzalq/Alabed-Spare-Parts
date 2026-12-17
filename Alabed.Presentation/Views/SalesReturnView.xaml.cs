// view for sales return
namespace Alabed.Views
{
    public partial class SalesReturnView : System.Windows.Controls.UserControl
    {
        public SalesReturnView() => InitializeComponent();
        private void OnPickRow(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (DataContext is Alabed.Presentation.Core.Returns.SalesReturnViewModel vm && (sender as System.Windows.Controls.DataGridRow)?.Item is Alabed.Presentation.Core.Returns.InvoicePick pick)
                vm.PickCommand.Execute(pick);
        }
    }
}
