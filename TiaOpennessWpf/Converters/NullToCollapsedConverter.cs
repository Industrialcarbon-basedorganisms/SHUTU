using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace TiaOpennessWpf.Converters;

/// <summary>
/// null → Visibility.Collapsed；非 null → Visible。
/// 用于可选集合（如 ComboBox 的 Options）：有选项才显示下拉，无则折叠。
/// </summary>
public sealed class NullToCollapsedConverter : IValueConverter
{
    public static readonly NullToCollapsedConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value == null || value == DependencyProperty.UnsetValue ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
