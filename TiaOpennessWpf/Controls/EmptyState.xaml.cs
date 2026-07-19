using System.Windows;
using System.Windows.Controls;

namespace TiaOpennessWpf.Controls;

/// <summary>
/// 通用空状态提示：图标 + 主文案 + 次提示（告诉用户该怎么操作）。
/// 用于列表/数据网格无数据时的友好占位，替代"空白一片"。
/// 用法：
///   <controls:EmptyState Message="暂无快照" Hint="点击上方「创建快照」开始" />
/// </summary>
public partial class EmptyState : UserControl
{
    public static readonly DependencyProperty MessageProperty =
        DependencyProperty.Register(nameof(Message), typeof(string), typeof(EmptyState),
            new PropertyMetadata("暂无数据"));

    public static readonly DependencyProperty HintProperty =
        DependencyProperty.Register(nameof(Hint), typeof(string), typeof(EmptyState),
            new PropertyMetadata(""));

    /// <summary>主提示文案（如"暂无快照"）。</summary>
    public string Message
    {
        get => (string)GetValue(MessageProperty);
        set => SetValue(MessageProperty, value);
    }

    /// <summary>次提示：告诉用户该怎么做（如"点击上方「创建快照」开始"）。</summary>
    public string Hint
    {
        get => (string)GetValue(HintProperty);
        set => SetValue(HintProperty, value);
    }

    public EmptyState()
    {
        InitializeComponent();
    }
}
