using System.Windows;
using System.Windows.Controls;
using Alabed.Presentation.Core.Common;

namespace Alabed.Controls;

public partial class DateField : UserControl
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(DateField),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((DateField)d).Refresh()));
    private bool pushing;

    public DateField() { InitializeComponent(); Refresh(); }
    /// <summary>dd/MM/yyyy, Latin digits. Empty when no date is chosen.</summary>
    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }

    private void Refresh()
    {
        if (ShownText is null) return;
        ShownText.Text = string.IsNullOrWhiteSpace(Text) ? "اختار التاريخ" : Text;
        if (AppFormat.TryParseDate(Text, out var d) && !pushing) { Cal.SelectedDate = d.ToDateTime(TimeOnly.MinValue); Cal.DisplayDate = Cal.SelectedDate.Value; }
    }

    private void OnPicked(object sender, SelectionChangedEventArgs e)
    {
        if (Cal.SelectedDate is not { } picked) return;
        pushing = true;
        Text = AppFormat.Date(DateOnly.FromDateTime(picked));
        pushing = false;
        CalendarPopup.IsOpen = false;
    }
}
