using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace PlcHmi.Framework.UI.Converters;

/// <summary>
/// 空字符串/null → Visibility.Collapsed；非空 → Visible。
/// 用于"断开原因"等可选文案：有内容才显示，无内容折叠（不占空间）。
/// </summary>
public sealed class EmptyToCollapsedConverter : IValueConverter
{
    /// <summary>单例（无状态）。</summary>
    public static readonly EmptyToCollapsedConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var isNullOrEmpty = string.IsNullOrEmpty(value as string);
        return isNullOrEmpty ? Visibility.Collapsed : Visibility.Visible;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
