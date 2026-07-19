using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using TiaOpennessWpf.Services;

namespace TiaOpennessWpf.Converters;

/// <summary>
/// ChangeType → 语义画刷：Added=绿、Removed=红、Modified=橙。
/// 画刷从 Application 资源取（支持浅/深色主题切换）。
/// </summary>
public sealed class ChangeTypeToBrushConverter : IValueConverter
{
    public static readonly ChangeTypeToBrushConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is ChangeType type)
        {
            return type switch
            {
                ChangeType.Added => FindBrush("StatusGoodBrush"),
                ChangeType.Removed => FindBrush("StatusBadBrush"),
                _ => FindBrush("StatusWaitingBrush"),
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
