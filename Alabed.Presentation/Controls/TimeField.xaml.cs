using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Alabed.Presentation.Core.Common;

namespace Alabed.Controls;

public partial class TimeField : UserControl
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(TimeField),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((TimeField)d).Show()));
    private bool busy;

    public TimeField()
    {
        InitializeComponent();
        for (var h = 1; h <= 12; h++) HourBox.Items.Add(h.ToString(CultureInfo.InvariantCulture));
        for (var m = 0; m < 60; m++) MinuteBox.Items.Add(m.ToString("00", CultureInfo.InvariantCulture));
        HalfBox.Items.Add("ص"); HalfBox.Items.Add("م");
        Show();
    }
    /// <summary>"2:30 م", 12-hour, Latin digits.</summary>
    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }

    private void Show()
    {
        if (HourBox is null || busy) return;
        busy = true;
        if (AppFormat.TryParseTime(Text, out var t))
        {
            var h12 = t.Hour % 12 == 0 ? 12 : t.Hour % 12;
            HourBox.SelectedIndex = h12 - 1; MinuteBox.SelectedIndex = t.Minute; HalfBox.SelectedIndex = t.Hour < 12 ? 0 : 1;
        }
        else { HourBox.SelectedIndex = -1; MinuteBox.SelectedIndex = -1; HalfBox.SelectedIndex = -1; }
        busy = false;
    }

    private void OnPicked(object sender, SelectionChangedEventArgs e)
    {
        if (busy || HourBox.SelectedIndex < 0 || MinuteBox.SelectedIndex < 0 || HalfBox.SelectedIndex < 0) return;
        busy = true;
        var h = HourBox.SelectedIndex + 1;
        var t = new TimeOnly(h % 12 + (HalfBox.SelectedIndex == 1 ? 12 : 0), MinuteBox.SelectedIndex);
        Text = AppFormat.Time(t);
        busy = false;
    }
}
