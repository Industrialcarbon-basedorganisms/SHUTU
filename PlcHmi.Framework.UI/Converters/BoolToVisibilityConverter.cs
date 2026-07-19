using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace PlcHmi.Framework.UI.Converters;

/// <summary>
/// bool → Visibility 转换器。true=Visible，false=Collapsed。
/// 用于根据 VM 状态控制 UI 元素显隐（如保存按钮仅在可保存时显示）。
/// </summary>
public sealed class BoolToVisibilityConverter : IValueConverter
{
    /// <summary>单例（无状态）。</summary>
    public static readonly BoolToVisibilityConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is bool b && b ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
