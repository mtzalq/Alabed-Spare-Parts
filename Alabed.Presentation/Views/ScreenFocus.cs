using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Alabed.Views
{
    /// <summary>
    /// Keyboard basics for every screen without its own focus logic: a screen opens with the cursor in its first field,
    /// and Enter in a single-line box moves to the next field (unless that box already has its own Enter action).
    /// The sales invoice has its own focus handling and is skipped.
    /// </summary>
    public static class ScreenFocus
    {
        private static bool registered;
        public static void Register()
        {
            if (registered) return;
            registered = true;
            EventManager.RegisterClassHandler(typeof(UserControl), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnLoaded));
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnLoaded));
            EventManager.RegisterClassHandler(typeof(TextBox), UIElement.PreviewKeyDownEvent, new KeyEventHandler(OnEnter));
        }

        private static bool Skip(DependencyObject d)
        {
            for (var p = d; p is not null; p = System.Windows.Media.VisualTreeHelper.GetParent(p) ?? LogicalTreeHelper.GetParent(p))
                if (p is SalesInvoiceView or DataGrid) return true;
            return false;
        }

        private static void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement fe || !ReferenceEquals(e.OriginalSource, sender)) return;
            if (fe is not (Window or UserControl) || Skip(fe) || fe is MainWindow) return;
            fe.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!fe.IsVisible || fe.IsKeyboardFocusWithin) return;
                fe.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            }), System.Windows.Threading.DispatcherPriority.Input);
        }

        private static void OnEnter(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter || sender is not TextBox tb || tb.AcceptsReturn || Skip(tb)) return;
            if (tb.InputBindings.OfType<System.Windows.Input.KeyBinding>().Any(b => b.Key is Key.Enter)) return;
            if (Keyboard.Modifiers != ModifierKeys.None) return;
            if (tb.Parent is ComboBox || tb.TemplatedParent is ComboBox) return;
            e.Handled = tb.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
        }
    }
}
