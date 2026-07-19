using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace PlcHmi.Framework.UI.Converters;

/// <summary>
/// 16进制颜色字符串（如 "#4F46E5"）→ SolidColorBrush。
/// 用于节点分类色条：宿主传入 hex 字符串，XAML 绑定为 Brush。
/// 空字符串返回透明 Brush（色条不可见）。
/// </summary>
public sealed class StringToBrushConverter : IValueConverter
{
    public static readonly StringToBrushConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is string hex && !string.IsNullOrWhiteSpace(hex))
        {
            try
            {
                var color = (Color)ColorConverter.ConvertFromString(hex);
                return new SolidColorBrush(color);
            }
            catch { }
        }
        return Brushes.Transparent;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
