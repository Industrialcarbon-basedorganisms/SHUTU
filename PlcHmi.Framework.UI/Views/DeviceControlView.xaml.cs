using System.Windows;
using System.Windows.Controls;
using PlcHmi.Framework.UI.Models;
using PlcHmi.Framework.UI.Services;
using PlcHmi.Framework.UI.ViewModels;
using PlcHmi.Net.Protocol;

namespace PlcHmi.Framework.UI.Views;

/// <summary>
/// 设备控制面板 —— 框架级可复用 UserControl。
///
/// 嵌入方式（委托注入，与 DiagnosticsView/SettingsView 同模式）：
///   &lt;ui:DeviceControlView x:Name="ControlPanel" /&gt;
///   ControlPanel.SetVariableSource(vm.BuildControlPoints);
///   ControlPanel.SetWriteCallback(vm.ExecuteWriteAsync);
///
/// 外部通过 DeviceKey 属性切换设备（或直接在 code-behind 设置 ViewModel.DeviceKey）。
/// </summary>
public partial class DeviceControlView : UserControl
{
    private readonly DeviceControlViewModel _viewModel = new();

    public static readonly DependencyProperty DeviceKeyProperty =
        DependencyProperty.Register(
            nameof(DeviceKey),
            typeof(string),
            typeof(DeviceControlView),
            new PropertyMetadata(null, OnDeviceKeyChanged));

    public static readonly DependencyProperty DeviceNameProperty =
        DependencyProperty.Register(
            nameof(DeviceName),
            typeof(string),
            typeof(DeviceControlView),
            new PropertyMetadata(string.Empty, OnDeviceNameChanged));

    public DeviceControlView()
    {
        InitializeComponent();
        TouchScrollHelper.EnableTouchScroll(LayoutRoot);
        DataContext = _viewModel;
    }

    /// <summary>当前设备键（变化时自动重新加载点位）。</summary>
    public string? DeviceKey
    {
        get => (string?)GetValue(DeviceKeyProperty);
        set => SetValue(DeviceKeyProperty, value);
    }

    /// <summary>当前设备显示名。</summary>
    public string DeviceName
    {
        get => (string)GetValue(DeviceNameProperty);
        set => SetValue(DeviceNameProperty, value);
    }

    /// <summary>注入可控点位源（宿主从 VariableStore 构建）。</summary>
    public void SetVariableSource(Func<IReadOnlyList<ControlPointItem>> source)
    {
        _viewModel.VariableSource = source;
        _viewModel.Reload();
    }

    /// <summary>注入写入委托（Server 端直接调 IPlcService；Client 端发 CommandMessage）。</summary>
    public void SetWriteCallback(
        Func<string, string, WriteType, double, bool, Task<(bool Success, string? Error)>> callback)
    {
        _viewModel.WriteCallback = callback;
    }

    private static void OnDeviceKeyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is DeviceControlView view)
            view._viewModel.DeviceKey = e.NewValue as string;
    }

    private static void OnDeviceNameChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is DeviceControlView view)
            view._viewModel.DeviceName = (string)e.NewValue;
    }
}
