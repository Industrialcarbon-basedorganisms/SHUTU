using System.Collections.ObjectModel;
using System.Windows;
using Prism.Mvvm;

namespace PlcHmi.Framework.UI.ViewModels;

/// <summary>
/// 诊断/通信监控 ViewModel —— 框架级可复用组件。
///
/// 设计理念：
///   框架层不知道 IPlcService/TcpServer 等具体类型，
///   宿主通过 SnapshotProvider 委托定时返回 DiagnosticsSnapshot。
///   VM 用 1 秒定时器轮询委托，更新 UI 绑定属性。
///
/// 数据流：
///   定时器(1s) → SnapshotProvider() → DiagnosticsSnapshot
///     → 更新 PlcConnected/Frames/Sessions 等属性 → INPC 通知 UI
/// </summary>
public sealed class DiagnosticsViewModel : BindableBase, IDisposable
{
    private readonly System.Timers.Timer _refreshTimer;
    private bool _disposed;

    // 帧速率计算：记录上次帧数和时间，本次差值 / 时间差 = 帧率
    private long _lastFrames;
    private DateTime _lastFrameRateTime = DateTime.UtcNow;

    /// <summary>
    /// 快照提供委托：宿主注入。
    /// 返回当前系统状态的完整快照。null=无数据源，页面显示占位符。
    /// </summary>
    public Func<DiagnosticsSnapshot>? SnapshotProvider { get; set; }

    // ===== PLC 统计属性 =====
    private bool _plcConnected;
    public bool PlcConnected { get => _plcConnected; private set => SetProperty(ref _plcConnected, value); }

    private string _plcAddress = string.Empty;
    public string PlcAddress { get => _plcAddress; private set => SetProperty(ref _plcAddress, value); }

    private long _totalFrames;
    public long TotalFrames { get => _totalFrames; private set => SetProperty(ref _totalFrames, value); }

    private double _frameRate;
    public double FrameRate { get => _frameRate; private set => SetProperty(ref _frameRate, value); }

    private string _plcLastChangeText = "—";
    public string PlcLastChangeText { get => _plcLastChangeText; private set => SetProperty(ref _plcLastChangeText, value); }

    private string _plcLastReason = string.Empty;
    public string PlcLastReason { get => _plcLastReason; private set => SetProperty(ref _plcLastReason, value); }

    // ===== 系统统计属性 =====
    private int _clientCount;
    public int ClientCount { get => _clientCount; private set => SetProperty(ref _clientCount, value); }

    private int _variableCount;
    public int VariableCount { get => _variableCount; private set => SetProperty(ref _variableCount, value); }

    private int _activeAlarmCount;
    public int ActiveAlarmCount { get => _activeAlarmCount; private set => SetProperty(ref _activeAlarmCount, value); }

    private string _uptimeText = "—";
    public string UptimeText { get => _uptimeText; private set => SetProperty(ref _uptimeText, value); }

    private DateTime _processStartUtc = DateTime.UtcNow;

    // ===== 客户端会话列表 =====
    public ObservableCollection<ClientSessionInfo> Sessions { get; } = new();

    /// <summary>标题（页面顶部显示）。</summary>
    public string Title { get => _title; set => SetProperty(ref _title, value); }
    private string _title = string.Empty;

    public DiagnosticsViewModel()
    {
        _refreshTimer = new System.Timers.Timer(1000) { AutoReset = true };
        _refreshTimer.Elapsed += (_, _) => Application.Current?.Dispatcher.BeginInvoke(Refresh);
        _refreshTimer.Start();
    }

    /// <summary>定时刷新：从 SnapshotProvider 获取快照，更新所有绑定属性。</summary>
    private void Refresh()
    {
        if (_disposed) return;
        var snapshot = SnapshotProvider?.Invoke();
        if (snapshot is null) return;

        PlcConnected = snapshot.PlcConnected;
        PlcAddress = snapshot.PlcAddress;
        TotalFrames = snapshot.TotalFrames;
        PlcLastChangeText = snapshot.PlcLastChangeUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "—";
        PlcLastReason = snapshot.PlcLastReason;
        ClientCount = snapshot.ClientCount;
        VariableCount = snapshot.VariableCount;
        ActiveAlarmCount = snapshot.ActiveAlarmCount;

        // 帧速率：本次帧数 - 上次帧数 / 经过秒数
        var now = DateTime.UtcNow;
        var elapsed = (now - _lastFrameRateTime).TotalSeconds;
        if (elapsed > 0.5) // 防除零
        {
            FrameRate = Math.Round((snapshot.TotalFrames - _lastFrames) / elapsed, 1);
            _lastFrames = snapshot.TotalFrames;
            _lastFrameRateTime = now;
        }

        // 运行时长
        if (snapshot.ProcessStartUtc != _processStartUtc)
            _processStartUtc = snapshot.ProcessStartUtc;
        var uptime = DateTime.UtcNow - _processStartUtc;
        UptimeText = uptime.TotalHours >= 1
            ? $"{(int)uptime.TotalHours}h {uptime.Minutes}m {uptime.Seconds}s"
            : $"{uptime.Minutes}m {uptime.Seconds}s";

        // 会话列表：简单替换（会话数通常很少，几十个以内）
        if (snapshot.Sessions.Count != Sessions.Count || !Sessions.SequenceEqual(snapshot.Sessions))
        {
            Sessions.Clear();
            foreach (var s in snapshot.Sessions)
                Sessions.Add(s);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _refreshTimer.Stop();
        _refreshTimer.Dispose();
    }
}
