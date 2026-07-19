using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using PlcHmi.Framework.Runtime.Alarming;

namespace PlcHmi.Framework.UI.Converters;

/// <summary>
/// 报警严重度 → 前景色（Critical=红/Warning=橙/Info=蓝）。
/// 用于报警列表按严重度着色，让操作员一眼区分优先级。
/// 通过 TryFindResource 从色板动态获取，跟随主题切换。
/// </summary>
[ValueConversion(typeof(AlarmSeverity), typeof(Brush))]
public sealed class AlarmSeverityToBrushConverter : IValueConverter
{
    private static readonly Brush FallbackBrush = new SolidColorBrush(Color.FromRgb(0x37, 0x99, 0xEB));

    static AlarmSeverityToBrushConverter()
    {
        FallbackBrush.Freeze();
    }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not AlarmSeverity severity)
            return FallbackBrush;

        var key = severity switch
        {
            AlarmSeverity.Critical => "StatusBadBrush",
            AlarmSeverity.Warning  => "StatusWaitingBrush",
            _                       => "AccentBrush",
        };

        return Application.Current?.TryFindResource(key) as Brush ?? FallbackBrush;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
