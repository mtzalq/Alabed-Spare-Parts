using System.Windows;
using System.Windows.Controls;

namespace Alabed.Views
{
    /// <summary>Shown (not modal) when the close-time backup failed. The owner can retry or close anyway (SYS-08).</summary>
    public sealed class BackupWarningWindow : Window
    {
        public BackupWarningWindow(Action retry, Action closeAnyway)
        {
            Title = "العابد لقطع الغيار";
            FlowDirection = FlowDirection.RightToLeft;
            SizeToContent = SizeToContent.WidthAndHeight;
            MaxWidth = 480;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.NoResize;
            Topmost = true;
            var text = new TextBlock
            {
                Text = "النسخة الاحتياطية متعملتش.\nبياناتك سليمة، بس مفيش نسخة جديدة منها النهاردة. تقدر تجرّب تاني، أو تقفل البرنامج وتتأكد من مساحة القرص بعدين.",
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(20, 20, 20, 12),
            };
            var retryBtn = new Button { Content = "جرّب تاني", Padding = new Thickness(16, 6, 16, 6), Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
            var closeBtn = new Button { Content = "اقفل برضه", Padding = new Thickness(16, 6, 16, 6), IsCancel = true };
            retryBtn.Click += (_, _) => { Close(); retry(); };
            closeBtn.Click += (_, _) => { Close(); closeAnyway(); };
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(20, 0, 20, 16) };
            row.Children.Add(retryBtn); row.Children.Add(closeBtn);
            var panel = new StackPanel(); panel.Children.Add(text); panel.Children.Add(row);
            Content = panel;
            Closing += (_, e) => { }; // X closes the warning only; the app stays alive until a button is chosen
        }
    }
}
