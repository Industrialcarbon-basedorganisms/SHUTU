using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace PlcHmi.Framework.UI.Converters;

/// <summary>
/// bool → 连接状态色 Brush 转换器。
/// true=在线（绿 OnlineBrush），false=离线（红 OfflineBrush），
/// 用于 PLC 连接/网络连接指示灯的 Ellipse.Fill 绑定。
///
/// 与 QualityToBrushConverter 的区别：本转换器表达"链路通断"（bool），
/// 后者表达"数据质量"（VariableQuality 三态）。
///
/// 回退画刷（资源缺失时）用冻结的静态实例，零分配 + 跨线程安全。
/// </summary>
public sealed class BoolToStatusBrushConverter : IValueConverter
{
    /// <summary>单例（无状态，复用减少分配）。</summary>
    public static readonly BoolToStatusBrushConverter Instance = new();

    /// <summary>资源缺失时的兜底画刷（冻结：零分配 + 跨线程访问）。</summary>
    private static readonly Brush FallbackOnline = CreateFrozen(Colors.Green);
    private static readonly Brush FallbackOffline = CreateFrozen(Colors.Red);

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var online = value is bool b && b;
        var key = online ? "OnlineBrush" : "OfflineBrush";
        return System.Windows.Application.Current?.TryFindResource(key) as Brush
               ?? (online ? FallbackOnline : FallbackOffline);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();

    /// <summary>创建冻结的 SolidColorBrush（不可变，跨线程安全，渲染更快）。</summary>
    private static Brush CreateFrozen(Color color)
    {
        var b = new SolidColorBrush(color);
        b.Freeze();
        return b;
    }
}

