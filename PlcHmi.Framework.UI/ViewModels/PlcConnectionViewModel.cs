using System.Collections.ObjectModel;
using System.Windows;
using PlcHmi.Net.Plc;
using Prism.Commands;
using Prism.Mvvm;

namespace PlcHmi.Framework.UI.ViewModels;

/// <summary>
/// PLC 连接状态页的 ViewModel —— 框架级可复用组件。
///
/// 数据流：
///   外部注入 IPlcService（连接状态/事件源）+ PlcConnectionOptions（静态配置展示）
///     → 订阅 ConnectionChanged（后台线程触发，须 Dispatcher marshal 到 UI 线程更新属性）
///       → 更新 IsConnected/LastReason/LastChangeTime + 追加历史记录
///         配置信息卡从 PlcConnectionOptions 一次性读取（IP/端口/DB块/轮询周期等，运行期不变）
///
/// 设计要点：
///   1) ConnectionChanged 在 PLC 轮询线程触发，绝不能直接改 UI 属性（跨线程异常），
///      用 Application.Current.Dispatcher.BeginInvoke 投递到 UI 线程。
///   2) 历史记录保留最近 N 条（默认 20），防止长时间运行后无限增长。
///   3) 解绑：Detach/Dispose 时取消事件订阅，避免阻止 GC（PLC 服务生命周期可能长于本页）。
/// </summary>
public sealed class PlcConnectionViewModel : BindableBase, IDisposable
{
    /// <summary>历史记录保留条数上限（FIFO，超出丢弃最早的）。</summary>
    private const int MaxHistory = 20;

    private readonly IPlcService _plc;
    private readonly PlcConnectionOptions _options;

    private bool _isConnected;
    private string _lastReason = string.Empty;
    private DateTime _lastChangeUtc;
    private bool _everConnected;

    /// <summary>保存配置命令（点击保存按钮触发，调用应用层注入的持久化委托）。</summary>
    public DelegateCommand SaveCommand { get; }

    public PlcConnectionViewModel(IPlcService plc, PlcConnectionOptions options)
    {
        _plc = plc;
        _options = options;
        // 初始状态：读 PLC 当前连接状态。若已连接（页面打开前就连上了），
        // 顺带补上 LastChangeUtc（用当前时间表示"已知处于连接态"）+ EverConnected，
        // 否则"最近变化"会显示空（default(DateTime)），看起来像没数据。
        var connected = plc.IsConnected;
        _isConnected = connected;
        if (connected)
        {
            _lastChangeUtc = DateTime.UtcNow;
            _everConnected = true;
        }
        _plc.ConnectionChanged += OnConnectionChanged;

        // 从原始配置初始化可编辑字段（深拷贝当前值，编辑不影响正在运行的 _options）
        _ipAddress = options.IpAddress;
        _port = options.Port;
        _rack = options.Rack;
        _slot = options.Slot;
        _hmiDbNumber = options.HmiDbNumber;
        _hmiDbByteCount = options.HmiDbByteCount;
        _pollIntervalMs = options.PollIntervalMs;
        _readTimeoutMs = options.ReadTimeoutMs;
        _writeTimeoutMs = options.WriteTimeoutMs;
        _reconnectBaseMs = options.ReconnectBaseMs;
        _reconnectMaxMs = options.ReconnectMaxMs;

        SaveCommand = new DelegateCommand(ExecuteSave, () => CanSave)
            .ObservesProperty(() => CanSave);
    }

    /// <summary>
    /// 注入持久化委托（应用层提供）。框架层不绑定具体配置文件格式，
    /// 由应用层决定怎么存（写 appsettings.json/注册表/数据库等）。
    /// </summary>
    public void SetPersistCallback(Func<PlcConnectionOptions, bool>? callback)
    {
        _persistCallback = callback;
        RaisePropertyChanged(nameof(CanSave));   // 驱动保存按钮可见性
        SaveCommand.RaiseCanExecuteChanged();    // 双保险：显式刷新命令可执行状态
    }

    /// <summary>
    /// 把当前编辑值打包成新的 PlcConnectionOptions（不改原对象），交给持久化委托。
    /// 保存策略=重启生效（不立即重连），由调用方在委托返回值体现成功与否。
    /// </summary>
    private void ExecuteSave()
    {
        if (_persistCallback is null) return;
        try
        {
            var edited = new PlcConnectionOptions
            {
                IpAddress = _ipAddress,
                Port = _port,
                CpuType = _options.CpuType,   // 枚举未提供编辑，沿用原值
                Rack = _rack,
                Slot = _slot,
                HmiDbNumber = _hmiDbNumber,
                HmiDbByteCount = _hmiDbByteCount,
                PollIntervalMs = _pollIntervalMs,
                ReadTimeoutMs = _readTimeoutMs,
                WriteTimeoutMs = _writeTimeoutMs,
                ReconnectBaseMs = _reconnectBaseMs,
                ReconnectMaxMs = _reconnectMaxMs,
                AutoConnect = _options.AutoConnect,
            };
            var ok = _persistCallback(edited);
            SaveStatus = ok
                ? "已保存，下次重启服务后生效"
                : "保存失败（查看日志）";
        }
        catch (Exception ex)
        {
            SaveStatus = $"保存失败：{ex.Message}";
        }
    }

    /// <summary>当前是否已连接 PLC（驱动状态灯绿/红）。</summary>
    public bool IsConnected
    {
        get => _isConnected;
        private set => SetProperty(ref _isConnected, value);
    }

    /// <summary>最近一次状态变化的原因（如"正常断开"/"连接超时"等，来自 PlcConnectionEventArgs.Reason）。</summary>
    public string LastReason
    {
        get => _lastReason;
        private set => SetProperty(ref _lastReason, value);
    }

    /// <summary>最近一次状态变化时间（UTC）。UI 转 LocalTime 显示。</summary>
    public DateTime LastChangeUtc
    {
        get => _lastChangeUtc;
        private set => SetProperty(ref _lastChangeUtc, value);
    }

    /// <summary>启动以来是否曾连接成功过（用于区分"从未连上"与"连上后断了"）。</summary>
    public bool EverConnected
    {
        get => _everConnected;
        private set => SetProperty(ref _everConnected, value);
    }

    /// <summary>连接状态变化历史（倒序：最新在前）。供页面时间线展示。</summary>
    public ObservableCollection<ConnectionHistoryEntry> History { get; } = new();

    // ---- 配置信息卡（可编辑：编辑后通过 SaveCommand 经 PersistCallback 持久化） ----
    // 框架层不知道配置文件格式（appsettings.json/注册表/数据库），持久化由应用层注入委托。

    /// <summary>保存委托（应用层注入）。返回 true=保存成功。null=未配置保存能力（按钮隐藏）。</summary>
    private Func<PlcConnectionOptions, bool>? _persistCallback;

    private string _ipAddress;
    private int _port;
    private short _rack;
    private short _slot;
    private int _hmiDbNumber;
    private int _hmiDbByteCount;
    private int _pollIntervalMs;
    private int _readTimeoutMs;
    private int _writeTimeoutMs;
    private int _reconnectBaseMs;
    private int _reconnectMaxMs;

    /// <summary>保存结果提示（成功/失败文案，空=无提示）。</summary>
    private string _saveStatus = string.Empty;

    public string IpAddress { get => _ipAddress; set => SetProperty(ref _ipAddress, value); }
    public int Port { get => _port; set => SetProperty(ref _port, value); }
    public string CpuType => _options.CpuType.ToString();   // 枚举只读（编辑需下拉框，暂不支持）
    public short Rack { get => _rack; set => SetProperty(ref _rack, value); }
    public short Slot { get => _slot; set => SetProperty(ref _slot, value); }
    public int HmiDbNumber { get => _hmiDbNumber; set => SetProperty(ref _hmiDbNumber, value); }
    public int HmiDbByteCount { get => _hmiDbByteCount; set => SetProperty(ref _hmiDbByteCount, value); }
    public int PollIntervalMs { get => _pollIntervalMs; set => SetProperty(ref _pollIntervalMs, value); }
    public int ReadTimeoutMs { get => _readTimeoutMs; set => SetProperty(ref _readTimeoutMs, value); }
    public int WriteTimeoutMs { get => _writeTimeoutMs; set => SetProperty(ref _writeTimeoutMs, value); }
    public int ReconnectBaseMs { get => _reconnectBaseMs; set => SetProperty(ref _reconnectBaseMs, value); }
    public int ReconnectMaxMs { get => _reconnectMaxMs; set => SetProperty(ref _reconnectMaxMs, value); }

    /// <summary>保存结果提示文案（成功/失败，驱动页面状态显示，空=无提示）。</summary>
    public string SaveStatus { get => _saveStatus; private set => SetProperty(ref _saveStatus, value); }

    /// <summary>是否可保存（应用层注入了持久化委托时才为 true，控制保存按钮可见性）。</summary>
    public bool CanSave => _persistCallback is not null;

    /// <summary>连接状态变化事件处理。PLC 轮询线程触发 → Dispatcher marshal 到 UI 线程。</summary>
    private void OnConnectionChanged(object? sender, PlcConnectionEventArgs e)
    {
        if (Application.Current is { } app)
            app.Dispatcher.BeginInvoke(new Action(() => ApplyChange(e)));
        else
            ApplyChange(e);   // 非 WPF 上下文（如单元测试）直接执行
    }

    /// <summary>在 UI 线程应用状态变化（更新属性 + 追加历史）。</summary>
    private void ApplyChange(PlcConnectionEventArgs e)
    {
        IsConnected = e.IsConnected;
        LastReason = e.Reason ?? string.Empty;
        LastChangeUtc = e.TimestampUtc;
        if (e.IsConnected) EverConnected = true;

        // 追加历史（最新在前）
        History.Insert(0, new ConnectionHistoryEntry(
            e.TimestampUtc, e.IsConnected, e.Reason));
        while (History.Count > MaxHistory)
            History.RemoveAt(History.Count - 1);
    }

    public void Dispose()
    {
        _plc.ConnectionChanged -= OnConnectionChanged;
    }
}

/// <summary>一条连接状态变化记录（历史时间线用）。</summary>
public sealed record ConnectionHistoryEntry(DateTime TimestampUtc, bool IsConnected, string? Reason)
{
    /// <summary>本地时间字符串（UI 显示用）。</summary>
    public string LocalTime => TimestampUtc.ToLocalTime().ToString("HH:mm:ss");

    /// <summary>状态文案（已连接/已断开）。</summary>
    public string StateText => IsConnected ? "已连接" : "已断开";
}
