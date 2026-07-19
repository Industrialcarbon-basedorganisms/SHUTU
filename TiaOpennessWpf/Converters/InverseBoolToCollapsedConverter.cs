using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace TiaOpennessWpf.Converters;

/// <summary>
/// bool → Visibility 的反向转换器。false=Visible，true=Collapsed。
/// 用于与 BoolToVisibilityConverter 互斥显示（如密码框 vs 普通文本框）。
/// </summary>
public sealed class InverseBoolToCollapsedConverter : IValueConverter
{
    public static readonly InverseBoolToCollapsedConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is bool b && !b ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
