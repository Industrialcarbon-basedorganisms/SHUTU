using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace TiaOpennessWpf.Converters;

/// <summary>
/// bool -> 状态符号（✓ / ✗），供环境检测列表显示。
/// </summary>
[ValueConversion(typeof(bool), typeof(string))]
public sealed class BoolToGlyphConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value == DependencyProperty.UnsetValue) return string.Empty;
        bool ok = value is bool b && b;
        return ok ? "\uE73E" : "\uE783"; // Fluent CheckMark / Error 字形
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
