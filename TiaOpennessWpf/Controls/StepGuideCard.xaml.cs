using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;

namespace TiaOpennessWpf.Controls;

/// <summary>
/// 一个引导步骤项：编号 + 文本 + 是否最后一步（控制箭头显隐）。
/// </summary>
public sealed class GuideStep
{
    public int Number { get; set; }
    public string Text { get; set; } = string.Empty;
    public bool IsLast { get; set; }
}

/// <summary>
/// 页面顶部的步骤引导卡片。首次用户不知道从何下手时，用 1-2-3 编号给出操作主线。
/// 例如审计页："①版本控制建快照 → ②回到本页选目录 → ③点开始审计"。
/// </summary>
public partial class StepGuideCard : UserControl
{
    /// <summary>引导步骤集合（页面 XAML 里直接塞 GuideStep 项）。</summary>
    public ObservableCollection<GuideStep> Steps { get; } = new();

    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(nameof(Title), typeof(string), typeof(StepGuideCard), new PropertyMetadata(""));

    /// <summary>引导卡标题（可选，显示在步骤上方；留空只显示步骤）。</summary>
    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public StepGuideCard()
    {
        InitializeComponent();
    }

    /// <summary>用户点 × 隐藏卡片。</summary>
    private void Dismiss_Click(object sender, RoutedEventArgs e) => Visibility = Visibility.Collapsed;
}
