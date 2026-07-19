using System.Collections.ObjectModel;
using System.Windows;
using Prism.Commands;
using Prism.Mvvm;
using PlcHmi.Framework.UI.Models;
using PlcHmi.Net.Protocol;

namespace PlcHmi.Framework.UI.ViewModels;

/// <summary>
/// 设备控制 ViewModel —— 框架级可复用组件。
///
/// 设计理念（与 SettingsView/AlarmView 同模式）：
///   框架层不知道 IPlcService / ClientConnection 等具体写入通道，
///   宿主通过两个委托注入：
///   - VariableSource：返回全部可控点位列表（ControlPointItem）
///   - WriteCallback：执行写入操作，返回 (Success, Error)
///
/// 数据流：
///   View 加载 → VariableSource() → 按 DeviceKey 过滤、按 Group 分组 → 显示
///   用户点击 ToggleButton/提交 → WriteCallback → 反馈结果
/// </summary>
public sealed class DeviceControlViewModel : BindableBase
{
    private string? _deviceKey;
    private string _deviceName = string.Empty;
    private bool _isBusy;
    private string _statusMessage = string.Empty;
    private bool _hasError;

    /// <summary>可控点位源委托（宿主注入，从 VariableStore 构建）。</summary>
    public Func<IReadOnlyList<ControlPointItem>>? VariableSource { get; set; }

    /// <summary>
    /// 写入委托（宿主注入）。
    /// 参数：deviceKey, pointName, writeType, numberValue, bitValue。
    /// 返回 (Success, Error)。
    /// </summary>
    public Func<string, string, WriteType, double, bool, Task<(bool Success, string? Error)>>? WriteCallback { get; set; }

    /// <summary>当前设备键（变化时重新加载点位）。</summary>
    public string? DeviceKey
    {
        get => _deviceKey;
        set
        {
            if (SetProperty(ref _deviceKey, value))
                Reload();
        }
    }

    /// <summary>当前设备显示名。</summary>
    public string DeviceName { get => _deviceName; set => SetProperty(ref _deviceName, value); }

    /// <summary>是否正在执行写入操作（禁用按钮防重复点击）。</summary>
    public bool IsBusy { get => _isBusy; set => SetProperty(ref _isBusy, value); }

    /// <summary>操作状态消息（成功/失败提示）。</summary>
    public string StatusMessage
    {
        get => _statusMessage;
        set { SetProperty(ref _statusMessage, value); }
    }

    /// <summary>是否有错误（控制状态消息颜色）。</summary>
    public bool HasError { get => _hasError; set => SetProperty(ref _hasError, value); }

    /// <summary>Bool 控制位列表（设备控制 + 阀门控制）。</summary>
    public ObservableCollection<ControlPointItem> BitControls { get; } = new();

    /// <summary>数值设定值列表。</summary>
    public ObservableCollection<ControlPointItem> NumberControls { get; } = new();

    public DelegateCommand<ControlPointItem> ToggleBitCommand { get; }
    public DelegateCommand<ControlPointItem> SubmitNumberCommand { get; }

    public DeviceControlViewModel()
    {
        ToggleBitCommand = new DelegateCommand<ControlPointItem>(async item => await ExecuteToggleBit(item));
        SubmitNumberCommand = new DelegateCommand<ControlPointItem>(async item => await ExecuteSubmitNumber(item));
    }

    /// <summary>重新加载点位（DeviceKey 变化或外部刷新时调用）。</summary>
    public void Reload()
    {
        BitControls.Clear();
        NumberControls.Clear();
        StatusMessage = string.Empty;
        HasError = false;

        if (VariableSource is null || string.IsNullOrEmpty(DeviceKey)) return;

        var allPoints = VariableSource();
        foreach (var pt in allPoints.Where(p => p.Key.StartsWith(DeviceKey + ".", StringComparison.OrdinalIgnoreCase)))
        {
            if (pt.Type == WriteType.Bit)
                BitControls.Add(pt);
            else
            {
                // 初始化数值输入默认值
                if (pt.Variable is not null)
                    pt.InputValue = pt.Variable.DisplayValue;
                NumberControls.Add(pt);
            }
        }
    }

    /// <summary>切换 Bool 控制位（ToggleButton 点击）。</summary>
    private async Task ExecuteToggleBit(ControlPointItem? item)
    {
        if (item is null || WriteCallback is null || IsBusy) return;

        // 取反当前值
        var currentVal = item.Variable?.BoolValue ?? false;
        var newVal = !currentVal;

        IsBusy = true;
        StatusMessage = $"正在写入 {item.DisplayName}={newVal}…";
        HasError = false;

        try
        {
            var (ok, err) = await WriteCallback(
                DeviceKey!, item.DisplayName, WriteType.Bit, 0, newVal);

            if (ok)
            {
                StatusMessage = $"{item.DisplayName} 已{(newVal ? "开启" : "关闭")}";
            }
            else
            {
                StatusMessage = $"操作失败：{err}";
                HasError = true;
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"操作异常：{ex.Message}";
            HasError = true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>提交数值写入（"写入"按钮）。</summary>
    private async Task ExecuteSubmitNumber(ControlPointItem? item)
    {
        if (item is null || WriteCallback is null || IsBusy) return;

        // 取输入值
        var inputText = item.InputValue;
        if (!double.TryParse(inputText, out var numVal))
        {
            StatusMessage = $"{item.DisplayName}：请输入有效数字";
            HasError = true;
            return;
        }

        IsBusy = true;
        StatusMessage = $"正在写入 {item.DisplayName}={numVal}…";
        HasError = false;

        try
        {
            var (ok, err) = await WriteCallback(
                DeviceKey!, item.DisplayName, WriteType.Number, numVal, false);

            if (ok)
            {
                StatusMessage = $"{item.DisplayName} 已设为 {numVal}";
            }
            else
            {
                StatusMessage = $"操作失败：{err}";
                HasError = true;
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"操作异常：{ex.Message}";
            HasError = true;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
