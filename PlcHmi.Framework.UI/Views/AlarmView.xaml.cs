using System.Windows;
using System.Windows.Controls;
using PlcHmi.Framework.Runtime.Alarming;
using PlcHmi.Framework.UI.Services;
using PlcHmi.Framework.UI.ViewModels;

namespace PlcHmi.Framework.UI.Views;

/// <summary>
/// 报警/事件列表 —— 框架级可复用 UserControl。
///
/// 嵌入方式（DependencyProperty 注入，与 PlcConnectionView 同模式）：
///   &lt;ui:AlarmView Tracker="{Binding MyAlarmTracker}" /&gt;
///
/// DataContext 策略（与 PlcConnectionView 一致）：
///   UserControl.DataContext 保持从父级继承（MainViewModel），供 Tracker 依赖属性绑定解析。
///   内部内容的绑定走 LayoutRoot.DataContext，它被设为 AlarmViewModel。
/// </summary>
public partial class AlarmView : UserControl
{
    public static readonly DependencyProperty TrackerProperty =
        DependencyProperty.Register(
            nameof(Tracker),
            typeof(AlarmTracker),
            typeof(AlarmView),
            new PropertyMetadata(null, OnTrackerChanged));

    private AlarmViewModel? _viewModel;

    public AlarmView()
    {
        InitializeComponent();
        TouchScrollHelper.EnableTouchScroll(LayoutRoot);
    }

    /// <summary>报警追踪器（数据源）。必填——设置后自动创建 VM 并开始订阅事件。</summary>
    public AlarmTracker? Tracker
    {
        get => (AlarmTracker?)GetValue(TrackerProperty);
        set => SetValue(TrackerProperty, value);
    }

    private static void OnTrackerChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((AlarmView)d).RebuildViewModel();

    /// <summary>
    /// Tracker 就绪后创建 VM，赋给 LayoutRoot.DataContext（不覆盖 UserControl.DataContext，
    /// 后者保持继承的 MainViewModel 供依赖属性绑定解析）。
    /// </summary>
    private void RebuildViewModel()
    {
        _viewModel?.Dispose();
        if (Tracker is { } tracker)
        {
            _viewModel = new AlarmViewModel(tracker);
            // 关键：设给内部内容根，而非 UserControl 自身（避免破坏依赖属性绑定的 DataContext 继承）
            LayoutRoot.DataContext = _viewModel;
        }
    }

    private void RefreshHistory_Click(object sender, RoutedEventArgs e)
        => _viewModel?.RefreshHistory();

    private void AlarmView_Unloaded(object sender, RoutedEventArgs e)
    {
        // 页面卸载时清理事件订阅，防止内存泄漏（Tab 切换时 UserControl 会 Unloaded）
        _viewModel?.Dispose();
        _viewModel = null;
    }
}
