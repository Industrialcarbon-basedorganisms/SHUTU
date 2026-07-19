using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using TiaOpennessWpf.Services;

namespace TiaOpennessWpf.Converters;

/// <summary>
/// AuditSeverity → 语义画刷转换器。
/// Error=红、Warning=橙、Info=灰。
/// 画刷从 Application 资源取（支持浅/深色主题切换）。
/// </summary>
public sealed class SeverityToBrushConverter : IValueConverter
{
    public static readonly SeverityToBrushConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is AuditSeverity severity)
        {
            return severity switch
            {
                AuditSeverity.Error => FindBrush("StatusBadBrush"),
                AuditSeverity.Warning => FindBrush("StatusWaitingBrush"),
                _ => FindBrush("TextSecondaryBrush"),
            };
        }
        return FindBrush("TextSecondaryBrush");
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();

    private static Brush FindBrush(string key) =>
        Application.Current.TryFindResource(key) as Brush
        ?? Brushes.Gray;
}
