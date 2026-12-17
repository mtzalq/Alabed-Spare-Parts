using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Alabed.Presentation.Core.Reports;

namespace Alabed.Views
{
    public partial class ReportsView : UserControl
    {
        public ReportsView() { InitializeComponent(); DataContextChanged += OnContext; }

        private void OnContext(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.OldValue is INotifyPropertyChanged o) o.PropertyChanged -= OnChanged;
            if (e.NewValue is INotifyPropertyChanged n) n.PropertyChanged += OnChanged;
            Rebuild();
        }
        private void OnChanged(object? s, PropertyChangedEventArgs e) { if (e.PropertyName == nameof(ReportsViewModel.Table)) Rebuild(); }

        // Columns come from the report's headers; each row is a string[] so cells bind by index. Numbers stay left-to-right and right-aligned.
        private void Rebuild()
        {
            Grid.Columns.Clear();
            var t = (DataContext as ReportsViewModel)?.Table;
            Grid.ItemsSource = t?.Rows;
            Summary.ItemsSource = t?.Summary;
            if (t is null) return;
            for (var i = 0; i < t.Headers.Count; i++)
            {
                var numeric = t.Rows.Count > 0 && t.Rows.All(r => IsNumber(r[i]));
                var style = new Style(typeof(TextBlock));
                if (numeric) { style.Setters.Add(new Setter(FlowDirectionProperty, FlowDirection.LeftToRight)); style.Setters.Add(new Setter(HorizontalAlignmentProperty, HorizontalAlignment.Right)); }
                Grid.Columns.Add(new DataGridTextColumn { Header = t.Headers[i], Binding = new Binding($"[{i}]") { Mode = BindingMode.OneWay }, Width = new DataGridLength(1, DataGridLengthUnitType.Star), ElementStyle = style });
            }
        }
        private static bool IsNumber(string s) => s.Length > 0 && s.All(c => char.IsDigit(c) || c is '.' or ',' or '-' or '%');
    }
}
