using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace TiaOpennessWpf.Converters;

/// <summary>
/// 值（字符串比较）等于 ConverterParameter 时返回 Visible，否则 Collapsed；
/// 若参数以 '!' 开头则逻辑反转（用于“非某值时可见”）。
/// </summary>
public sealed class EqualityToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value == DependencyProperty.UnsetValue) return Visibility.Collapsed;
        var p = parameter as string ?? string.Empty;
        bool invert = p.StartsWith("!");
        if (invert) p = p.Substring(1);
        bool eq = string.Equals(value?.ToString(), p, StringComparison.OrdinalIgnoreCase);
        if (invert) eq = !eq;
        return eq ? Visibility.Visible : Visibility.Collapsed;
    }

    // 单向转换器；ConvertBack 不应被触发。返回 DoNothing 而非抛异常，避免误接双向绑定时崩溃。
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Binding.DoNothing;
}
