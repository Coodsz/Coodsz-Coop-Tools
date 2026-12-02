using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace CoopCompatScanner;

/// <summary>Everything inside the Coop Compat Scanner window. Its data comes from a <see cref="ScannerViewModel"/>.</summary>
public partial class ScannerView : UserControl
{
    /// <summary>Builds the view; the window (or the render mode) sets its DataContext.</summary>
    public ScannerView() => InitializeComponent();
}

/// <summary>Hides an element while the bound value is true (the hint that shows until a row is selected).</summary>
public sealed class HiddenWhenTrue : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    /// <inheritdoc />
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
