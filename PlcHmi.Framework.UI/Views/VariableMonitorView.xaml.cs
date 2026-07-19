using System.Windows;
using System.Windows.Controls;
using PlcHmi.Framework.Runtime;
using PlcHmi.Framework.UI.ViewModels;

namespace PlcHmi.Framework.UI.Views;

/// <summary>
/// 变量监视表 —— 框架级可复用 UserControl。
///
/// 嵌入方式（DependencyProperty 注入，与现有手动 DataContext 风格一致，不引入 Prism Region）：
///   &lt;ui:VariableMonitorView Store="{Binding MyStore}"
///                            Filter="{Binding MyFilter}"
///                            Title="实时变量" /&gt;
///
/// 外部在配置热重载（store 内容变更）后，重新设置 Store 属性即可触发重建行集合。
/// LiveVariable 自带 INPC，PLC 来帧时单元格值自动刷新，View/VM 无需逐值中转。
/// </summary>
public partial class VariableMonitorView : UserControl
{
    public static readonly DependencyProperty StoreProperty =
        DependencyProperty.Register(
            nameof(Store),
            typeof(VariableStore),
            typeof(VariableMonitorView),
            new PropertyMetadata(null, OnStoreChanged));

    /// <summary>
    /// 过滤器（项目层注入的筛选条件）。为 null 时显示全部。
    /// 支持双向：绑定属性或代码设置都会触发行集合重建。
    /// </summary>
    public static readonly DependencyProperty FilterProperty =
        DependencyProperty.Register(
            nameof(Filter),
            typeof(Func<LiveVariable, bool>),
            typeof(VariableMonitorView),
            new PropertyMetadata(null, OnFilterChanged));

    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(
            nameof(Title),
            typeof(string),
            typeof(VariableMonitorView),
            new PropertyMetadata(string.Empty, OnTitleChanged));

    /// <summary>
    /// 设备键过滤（框架级通用能力）。非空时仅显示该设备的变量（大小写不敏感）。
    /// 项目层只需绑定设备键字符串（如 "TankC"），无需各自写过滤 Lambda。
    /// 与 Filter 叠加（AND 语义）。
    /// </summary>
    public static readonly DependencyProperty DeviceKeyProperty =
        DependencyProperty.Register(
            nameof(DeviceKey),
            typeof(string),
            typeof(VariableMonitorView),
            new PropertyMetadata(null, OnDeviceKeyChanged));

    private readonly VariableMonitorViewModel _viewModel = new();

    public VariableMonitorView()
    {
        InitializeComponent();
        DataContext = _viewModel;
    }

    /// <summary>
    /// View 卸载时释放 VM（取消 Store.Changed 事件订阅 + 停统计定时器），
    /// 避免 store 比 View 长命时的悬挂订阅泄漏。VM.Dispose 幂等，重复卸载安全。
    /// </summary>
    private void VariableMonitorView_Unloaded(object sender, RoutedEventArgs e)
        => _viewModel.Dispose();

    /// <summary>数据源：变量注册表（必填）。设置后立即重建行集合。</summary>
    public VariableStore? Store
    {
        get => (VariableStore?)GetValue(StoreProperty);
        set => SetValue(StoreProperty, value);
    }

    /// <summary>过滤器：如 v => v.DeviceKey == "TankC" 聚焦单设备。</summary>
    public Func<LiveVariable, bool>? Filter
    {
        get => (Func<LiveVariable, bool>?)GetValue(FilterProperty);
        set => SetValue(FilterProperty, value);
    }

    /// <summary>页面标题。</summary>
    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>设备键过滤（非空时仅显示该设备的变量）。框架级通用能力。</summary>
    public string? DeviceKey
    {
        get => (string?)GetValue(DeviceKeyProperty);
        set => SetValue(DeviceKeyProperty, value);
    }

    private static void OnStoreChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is VariableMonitorView view)
            view._viewModel.Attach(e.NewValue as VariableStore);
    }

    private static void OnFilterChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is VariableMonitorView view)
            view._viewModel.SetFilter(e.NewValue as Func<LiveVariable, bool>);
    }

    private static void OnDeviceKeyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is VariableMonitorView view)
            view._viewModel.SetDeviceKey(e.NewValue as string);
    }

    private static void OnTitleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is VariableMonitorView view)
            view._viewModel.Title = (string)e.NewValue;
    }
}
