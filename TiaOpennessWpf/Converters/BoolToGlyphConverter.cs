using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using MaterialDesignThemes.Wpf;

namespace TiaOpennessWpf.Converters;

/// <summary>
/// bool -> 状态图标（✓ / ✗），供环境检测列表显示。
/// </summary>
[ValueConversion(typeof(bool), typeof(PackIconKind))]
public sealed class BoolToGlyphConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value == DependencyProperty.UnsetValue) return PackIconKind.HelpCircleOutline;
        bool ok = value is bool b && b;
        return ok ? PackIconKind.CheckCircle : PackIconKind.CloseCircle; // 成功 / 失败
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
