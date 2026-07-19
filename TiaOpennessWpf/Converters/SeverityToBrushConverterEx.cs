using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using TiaOpennessWpf.Services;

namespace TiaOpennessWpf.Converters;

/// <summary>
/// NotifySeverity → 语义画刷（Toast 浮层专用）。
/// 与 AuditSeverity 的 SeverityToBrushConverter 区分：本转换器覆盖 Success（绿色）。
/// </summary>
public sealed class SeverityToBrushConverterEx : IValueConverter
{
    public static readonly SeverityToBrushConverterEx Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is NotifySeverity severity)
        {
            return severity switch
            {
                NotifySeverity.Success => FindBrush("StatusGoodBrush"),
                NotifySeverity.Warning => FindBrush("StatusWaitingBrush"),
                NotifySeverity.Error => FindBrush("StatusBadBrush"),
                _ => FindBrush("AccentBrush"),
            };
        }
        return FindBrush("AccentBrush");
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();

    private static Brush FindBrush(string key) =>
        Application.Current.TryFindResource(key) as Brush ?? Brushes.Gray;
}

/// <summary>
/// NotifySeverity → 背景色（半透明，Toast 卡片左侧色条 / InfoBar 背景用）。
/// </summary>
public sealed class SeverityToSubtleBrushConverter : IValueConverter
{
    public static readonly SeverityToSubtleBrushConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is NotifySeverity severity)
        {
            return severity switch
            {
                NotifySeverity.Success => FindBrush("StatusGoodBrush"),
                NotifySeverity.Warning => FindBrush("StatusWaitingBrush"),
                NotifySeverity.Error => FindBrush("StatusBadBrush"),
                _ => FindBrush("AccentBrush"),
            };
        }
        return FindBrush("AccentBrush");
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();

    private static Brush FindBrush(string key) =>
        Application.Current.TryFindResource(key) as Brush ?? Brushes.Gray;
}
