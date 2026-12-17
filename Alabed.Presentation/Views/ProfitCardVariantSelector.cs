using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Alabed.Presentation.Core.Dashboard;

namespace Alabed.Views;

/// <summary>Which profit card layout to show: A = one hero number, B = the equation as a statement.</summary>
public sealed class ProfitCardVariantSelector : DataTemplateSelector
{
    public DataTemplate? VariantA { get; set; }
    public DataTemplate? VariantB { get; set; }

    public override DataTemplate? SelectTemplate(object item, DependencyObject container) =>
        item is ProfitCardViewModel { Variant: "B" } ? VariantB : VariantA;
}

/// <summary>Turns a 0..1 share into a pixel width on a fixed track.</summary>
public sealed class ShareWidthConverter : IValueConverter
{
    public double Track { get; set; } = 230;

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is double share && !double.IsNaN(share) ? Math.Max(3.0, Math.Min(1.0, share) * Track) : 3.0;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
