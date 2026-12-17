using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Alabed.Presentation.Core.History;

namespace Alabed.Views;

public partial class InvoiceHistoryView : UserControl
{
    public InvoiceHistoryView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => ApplyPartyHeader();
        Loaded += (_, _) => { ApplyPartyHeader(); BuildColumnChooser(); };
    }

    private void ApplyPartyHeader()
    {
        if (DataContext is InvoiceHistoryViewModel vm) ColParty.Header = vm.PartyHeader;
    }

    /// <summary>One checkbox per column; unchecking hides it on screen (export keeps every column).</summary>
    private void BuildColumnChooser()
    {
        ColumnsPanel.Children.Clear();
        foreach (var col in HistoryGrid.Columns)
        {
            var cb = new CheckBox { Content = col.Header?.ToString() ?? "", IsChecked = col.Visibility == Visibility.Visible, Margin = new Thickness(0, 2, 0, 2) };
            cb.Checked += (_, _) => col.Visibility = Visibility.Visible;
            cb.Unchecked += (_, _) => col.Visibility = Visibility.Collapsed;
            ColumnsPanel.Children.Add(cb);
        }
    }

    private void OnColumns(object sender, RoutedEventArgs e) => ColumnsPopup.IsOpen = true;
}
