using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace TiaOpennessWpf.Controls;

/// <summary>
/// 紧凑帮助按钮：页头旁一个小「?」图标，点击弹出操作指引浮层。
/// 解决 StepGuideCard 占空间大的问题——平时只占 22×22，需要时点开看。
/// Steps 属性沿用 GuideStep 集合（与 StepGuideCard 一致，迁移成本低）。
/// </summary>
public partial class HelpButton : UserControl
{
    /// <summary>引导步骤集合（与 StepGuideCard 共用 GuideStep）。</summary>
    public ObservableCollection<GuideStep> Steps { get; } = new();

    public HelpButton()
    {
        InitializeComponent();
    }

    private void Trigger_Click(object sender, RoutedEventArgs e)
    {
        // 切换显隐：点已打开则关，点关闭则开
        HelpPopup.IsOpen = !HelpPopup.IsOpen;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => HelpPopup.IsOpen = false;

    /// <summary>响应用户按 Esc 关闭（StaysOpen=False 已能点外部关闭，这是补充）。</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && HelpPopup.IsOpen)
        {
            HelpPopup.IsOpen = false;
            e.Handled = true;
        }
        base.OnKeyDown(e);
    }
}
