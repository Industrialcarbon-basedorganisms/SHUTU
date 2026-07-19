using System.Windows;
using System.Windows.Controls;
using PlcHmi.Framework.UI.Services;
using PlcHmi.Framework.UI.ViewModels;
using PlcHmi.Net.Plc;

namespace PlcHmi.Framework.UI.Views;

/// <summary>
/// PLC 连接状态页 —— 框架级可复用 UserControl。
///
/// DataContext 策略（解决绑定死循环）：
///   UserControl.DataContext 保持从父级继承（MainViewModel），供 PlcService/Options/PersistCallback
///   三个依赖属性的 {Binding} 解析。内部内容的绑定（IsConnected/配置项/历史等）走 LayoutRoot.DataContext，
///   它被设为 PlcConnectionViewModel。这样两套绑定互不干扰。
///
/// 嵌入方式：
///   &lt;ui:PlcConnectionView PlcService="{Binding MyPlcService}"
///                          Options="{Binding MyPlcOptions}" /&gt;
///   持久化委托通过 PersistCallback 依赖属性或 SetPersistCallback 方法注入。
/// </summary>
public partial class PlcConnectionView : UserControl
{
    public static readonly DependencyProperty PlcServiceProperty =
        DependencyProperty.Register(
            nameof(PlcService),
            typeof(IPlcService),
            typeof(PlcConnectionView),
            new PropertyMetadata(null, OnSourceChanged));

    public static readonly DependencyProperty OptionsProperty =
        DependencyProperty.Register(
            nameof(Options),
            typeof(PlcConnectionOptions),
            typeof(PlcConnectionView),
            new PropertyMetadata(null, OnSourceChanged));

    /// <summary>持久化委托（应用层注入）。null=只读模式，不显示保存按钮。</summary>
    public static readonly DependencyProperty PersistCallbackProperty =
        DependencyProperty.Register(
            nameof(PersistCallback),
            typeof(Func<PlcConnectionOptions, bool>),
            typeof(PlcConnectionView),
            new PropertyMetadata(null, OnPersistCallbackChanged));

    private PlcConnectionViewModel? _viewModel;

    public PlcConnectionView()
    {
        InitializeComponent();
        TouchScrollHelper.EnableTouchScroll(LayoutRoot);
    }

    /// <summary>PLC 服务（连接状态/事件源）。必填。</summary>
    public IPlcService? PlcService
    {
        get => (IPlcService?)GetValue(PlcServiceProperty);
        set => SetValue(PlcServiceProperty, value);
    }

    /// <summary>PLC 连接配置（IP/端口/DB块等，展示用）。必填。</summary>
    public PlcConnectionOptions? Options
    {
        get => (PlcConnectionOptions?)GetValue(OptionsProperty);
        set => SetValue(OptionsProperty, value);
    }

    /// <summary>持久化委托（应用层注入，决定怎么存）。null=只读模式。</summary>
    public Func<PlcConnectionOptions, bool>? PersistCallback
    {
        get => (Func<PlcConnectionOptions, bool>?)GetValue(PersistCallbackProperty);
        set => SetValue(PersistCallbackProperty, value);
    }

    // PlcService 和 Options 任意一个变化都尝试重建 VM（两个就绪后才创建）
    private static void OnSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((PlcConnectionView)d).RebuildViewModel();

    private static void OnPersistCallbackChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is PlcConnectionView view && view._viewModel is { } vm)
            vm.SetPersistCallback(e.NewValue as Func<PlcConnectionOptions, bool>);
    }

    /// <summary>
    /// 两个数据源都就绪后创建 VM，赋给 LayoutRoot.DataContext（不覆盖 UserControl.DataContext，
    /// 后者保持继承的 MainViewModel 供依赖属性绑定解析）。
    /// </summary>
    private void RebuildViewModel()
    {
        _viewModel?.Dispose();
        if (PlcService is { } plc && Options is { } opt)
        {
            _viewModel = new PlcConnectionViewModel(plc, opt);
            // 同步已设置的持久化委托
            if (PersistCallback is { } cb)
                _viewModel.SetPersistCallback(cb);
            // 关键：设给内部内容根，而非 UserControl 自身（避免破坏依赖属性绑定的 DataContext 继承）
            LayoutRoot.DataContext = _viewModel;
        }
    }
}
