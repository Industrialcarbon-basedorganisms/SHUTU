using System.Collections;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Data;

namespace TiaOpennessWpf.Converters;

/// <summary>
/// 集合为空（或 null）时返回 Visible，否则 Collapsed（用于空状态提示）。
/// 传入 ConverterParameter 含 "inverse" 时取反：有元素才 Visible。
/// </summary>
public sealed class CollectionEmptyToVisibleConverter : IValueConverter
{
    public static readonly CollectionEmptyToVisibleConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value == DependencyProperty.UnsetValue) return Visibility.Collapsed;
        bool hasItems = value is IEnumerable enumerable && enumerable.Cast<object>().Any();
        bool inverse = parameter is string s && s.Contains("inverse", System.StringComparison.OrdinalIgnoreCase);
        if (inverse)
            return hasItems ? Visibility.Visible : Visibility.Collapsed;
        return hasItems ? Visibility.Collapsed : Visibility.Visible;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
