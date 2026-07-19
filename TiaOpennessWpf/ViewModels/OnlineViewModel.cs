using System.Collections.ObjectModel;
using System.Windows;
using TiaOpennessWpf.Views;

namespace TiaOpennessWpf.ViewModels;

/// <summary>
/// 下载与在线 页面视图模型：下载 / 上传 / 获取在线状态 / 离线在线比较。
/// deviceName / ipAddress 等留空时使用当前选中 PLC 或默认接口。
/// 结果以纯文本展示在 Results 中（含差异树、状态等）。
/// </summary>
public sealed class OnlineViewModel : ViewModelBase
{
    private readonly MainViewModel _main;
    private string _deviceName = string.Empty;
    private string _ipAddress = string.Empty;
    private string _downloadOptions = "Software";
    private bool _stopBefore = true;
    private bool _startAfter = true;
    private string _results = "连接 PLC 后，可获取在线状态、下载/上传程序、或比较离线在线差异。";
    private bool _isBusy;

    public OnlineViewModel() : this(App.MainVm) { }

    public OnlineViewModel(MainViewModel main)
    {
        _main = main;
        OnlineStateCmd = new RelayCommand(() => OnlineStateAsync(), () => !IsBusy);
        DownloadCmd = new RelayCommand(() => DownloadAsync(), () => !IsBusy);
        UploadCmd = new RelayCommand(() => UploadAsync(), () => !IsBusy && !string.IsNullOrWhiteSpace(IpAddress));
        CompareCmd = new RelayCommand(() => CompareAsync(), () => !IsBusy);
        RunCmd = new RelayCommand(() => RunAsync(), () => !IsBusy);
        StopCmd = new RelayCommand(() => StopAsync(), () => !IsBusy);
        OpenDiagnosticsCmd = new RelayCommand(() => _main.ShowDialogWithMask(new BaseDialog("诊断与信息", new DiagnosticsView(), 840, 600)));
    }

    public string DeviceName { get => _deviceName; set => Set(ref _deviceName, value); }
    /// <summary>设备名下拉数据源（共享自 HardwareViewModel.Devices）。</summary>
    public ObservableCollection<string> Devices => _main.HardwareVm.Devices;

    /// <summary>去除设备名中的 [型号] 后缀（如 "PLC_1 [CPU 1511-1 PN]" → "PLC_1"），用于传递给工具。</summary>
    private string CleanDeviceName =>
        (string.IsNullOrWhiteSpace(DeviceName) ? _main.SelectedPlc : DeviceName.Split('[')[0].Trim()) ?? string.Empty;
    public string IpAddress { get => _ipAddress; set { if (Set(ref _ipAddress, value)) UploadCmd.RaiseCanExecuteChanged(); } }
    public string DownloadOptions { get => _downloadOptions; set => Set(ref _downloadOptions, value); }
    public bool StopBefore { get => _stopBefore; set => Set(ref _stopBefore, value); }
    public bool StartAfter { get => _startAfter; set => Set(ref _startAfter, value); }

    public string Results
    {
        get => _results;
        set => Set(ref _results, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (!Set(ref _isBusy, value)) return;
            OnlineStateCmd.RaiseCanExecuteChanged();
            DownloadCmd.RaiseCanExecuteChanged();
            UploadCmd.RaiseCanExecuteChanged();
            CompareCmd.RaiseCanExecuteChanged();
            RunCmd.RaiseCanExecuteChanged();
            StopCmd.RaiseCanExecuteChanged();
        }
    }

    public RelayCommand OnlineStateCmd { get; }
    public RelayCommand DownloadCmd { get; }
    public RelayCommand UploadCmd { get; }
    public RelayCommand CompareCmd { get; }
    public RelayCommand RunCmd { get; }
    public RelayCommand StopCmd { get; }
    public RelayCommand OpenDiagnosticsCmd { get; }

    private async Task OnlineStateAsync()
    {
        IsBusy = true;
        try
        {
            var (text, err) = await _main.RunAsync("tia_online_state",
                new() { ["deviceName"] = CleanDeviceName }, "获取在线状态", showBusy: false);
            Results = text;
            if (!err) _main.Notify.Success("已获取在线状态");
            else if (text != "MCP 服务未启动") _main.Notify.Warning("获取在线状态失败：" + text);
        }
        finally { IsBusy = false; }
    }

    private async Task DownloadAsync()
    {
        IsBusy = true;
        try
        {
            var (text, err) = await _main.RunAsync("tia_download",
                new()
                {
                    ["deviceName"] = CleanDeviceName,
                    ["options"] = DownloadOptions ?? "Software",
                    ["stopBefore"] = StopBefore,
                    ["startAfter"] = StartAfter,
                }, "下载到 PLC", showBusy: false);
            Results = text;
            if (!err) _main.Notify.Success("下载完成");
            else if (text != "MCP 服务未启动") _main.Notify.Warning("下载失败：" + text);
        }
        finally { IsBusy = false; }
    }

    private async Task UploadAsync()
    {
        if (string.IsNullOrWhiteSpace(IpAddress)) return;
        IsBusy = true;
        try
        {
            var (text, err) = await _main.RunAsync("tia_upload",
                new() { ["ipAddress"] = IpAddress }, "上传 PLC 站", showBusy: false);
            Results = text;
            if (!err) _main.Notify.Success("上传完成");
            else if (text != "MCP 服务未启动") _main.Notify.Warning("上传失败：" + text);
        }
        finally { IsBusy = false; }
    }

    private async Task CompareAsync()
    {
        IsBusy = true;
        try
        {
            var (text, err) = await _main.RunAsync("tia_compare_online", new(), "比较离线 / 在线", showBusy: false);
            Results = text;
            if (!err) _main.Notify.Success("离线/在线比较完成");
            else if (text != "MCP 服务未启动") _main.Notify.Warning("比较失败：" + text);
        }
        finally { IsBusy = false; }
    }

    private async Task RunAsync()
    {
        IsBusy = true;
        try
        {
            var (text, err) = await _main.RunAsync("tia_plc_run",
                new() { ["deviceName"] = CleanDeviceName }, "PLC 置 RUN", showBusy: false);
            Results = text;
            if (!err) _main.Notify.Success("PLC 已置为 RUN");
            else if (text != "MCP 服务未启动") _main.Notify.Warning("操作失败：" + text);
        }
        finally { IsBusy = false; }
    }

    private async Task StopAsync()
    {
        IsBusy = true;
        try
        {
            var (text, err) = await _main.RunAsync("tia_plc_stop",
                new() { ["deviceName"] = CleanDeviceName }, "PLC 置 STOP", showBusy: false);
            Results = text;
            if (!err) _main.Notify.Success("PLC 已置为 STOP");
            else if (text != "MCP 服务未启动") _main.Notify.Warning("操作失败：" + text);
        }
        finally { IsBusy = false; }
    }
}
