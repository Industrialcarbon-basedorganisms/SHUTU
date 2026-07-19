using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using PlcHmi.Framework.Runtime;

namespace PlcHmi.Framework.UI.Converters;

/// <summary>
/// VariableQuality → 状态色 Brush 转换器。
/// 把数据质量三态映射到 SharedColors 定义的状态色（Good=绿/Bad=红/Waiting=琥珀），
/// 用于变量监视表的质量列着色与状态指示灯。
///
/// 用法：&lt;TextBlock Foreground="{Binding Quality, Converter={StaticResource QualityToBrush}}" /&gt;
///
/// 回退画刷（资源缺失时）用冻结的静态实例，零分配 + 跨线程安全。
/// </summary>
public sealed class QualityToBrushConverter : IValueConverter
{
    /// <summary>单例（无状态，WPF 转换器惯例复用同一实例减少分配）。</summary>
    public static readonly QualityToBrushConverter Instance = new();

    /// <summary>资源缺失时的兜底画刷（冻结：零分配 + 跨线程访问）。</summary>
    private static readonly Brush FallbackBrush = CreateFrozen(Colors.Gray);

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not VariableQuality q)
            return FallbackBrush;

        // 质量三态 → SharedColors 定义的状态色资源键。
        // 当前前后景共用同一色键（无淡色背景需求）；未来若需淡色背景，
        // 在 SharedColors 补 "StatusGoodBackgroundBrush" 等键并在此区分 parameter。
        var key = q switch
        {
            VariableQuality.Good           => "StatusGoodBrush",
            VariableQuality.Bad            => "StatusBadBrush",
            VariableQuality.WaitingForData => "StatusWaitingBrush",
            _                              => "TextSecondaryBrush",
        };
        // 查找应用级资源（SharedColors.xaml 须已合并进 App.Resources）
        return System.Windows.Application.Current?.TryFindResource(key) as Brush ?? FallbackBrush;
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

