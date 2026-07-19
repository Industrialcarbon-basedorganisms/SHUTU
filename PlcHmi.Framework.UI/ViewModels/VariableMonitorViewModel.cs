using System.Collections.ObjectModel;
using PlcHmi.Framework.Runtime;
using Prism.Mvvm;

namespace PlcHmi.Framework.UI.ViewModels;

/// <summary>
/// 变量监视表的 ViewModel —— 框架级可复用组件。
///
/// 数据流：
///   外部注入 VariableStore（DataGrid 数据源）+ 可选 Filter（项目层传入的筛选条件）
///     → 重建行集合（store.All.Values 经 Filter 过滤后填入 ObservableCollection）
///       → DataGrid 绑定行集合，每行 LiveVariable 自带 INPC，PLC 来帧时 UpdateValue 自动刷新单元格
///         统计计数（Good/Bad/Waiting）由定时器节流重算（1 秒一次，避免订阅 1000+ 变量的 INPC 开销）
///
/// 设计要点：
///   1) LiveVariable 是 store 的活引用（浅拷贝快照语义），store.Rebuild 后旧引用会被 Dispose，
///      因此外部须在配置热重载后重新调用 Reload() 重建行集合（由 View 的依赖属性变更回调驱动）。
///   2) 统计用 store.ForEach（零分配锁内回调），不用 All.Values.Count（O(n) 拷贝）。
///   3) Filter 为 null 时显示全部；项目层可传入如 v => v.DeviceKey == "TankC" 来聚焦单设备。
/// </summary>
public sealed class VariableMonitorViewModel : BindableBase, IDisposable
{
    private VariableStore? _store;
    private Func<LiveVariable, bool>? _filter;
    private string? _deviceKey;
    private string _title = string.Empty;

    // 统计计数（节流重算，避免逐帧更新）
    private int _totalCount;
    private int _goodCount;
    private int _badCount;
    private int _waitingCount;

    private readonly System.Timers.Timer _statsTimer;

    /// <summary>行集合：DataGrid 的 ItemsSource。元素是 LiveVariable（自带 INPC）。</summary>
    public ObservableCollection<LiveVariable> Variables { get; } = new();

    /// <summary>标题（页面顶部显示）。</summary>
    public string Title
    {
        get => _title;
        set => SetProperty(ref _title, value);
    }

    public int TotalCount
    {
        get => _totalCount;
        private set => SetProperty(ref _totalCount, value);
    }

    public int GoodCount
    {
        get => _goodCount;
        private set => SetProperty(ref _goodCount, value);
    }

    public int BadCount
    {
        get => _badCount;
        private set => SetProperty(ref _badCount, value);
    }

    public int WaitingCount
    {
        get => _waitingCount;
        private set => SetProperty(ref _waitingCount, value);
    }

    public VariableMonitorViewModel()
    {
        // 统计节流定时器：1 秒重算一次质量分布。
        // 不订阅每个 LiveVariable.PropertyChanged（1000+ 变量订阅 + 频繁 Quality 切换会放大 INPC 开销），
        // 改为定时扫描——与现有 Server 端 1 秒刷新节奏一致，工业现场 1 秒粒度足够。
        _statsTimer = new System.Timers.Timer(1000) { AutoReset = true };
        _statsTimer.Elapsed += (_, _) => RefreshStats();
    }

    /// <summary>
    /// 绑定数据源（由 View 的依赖属性变更回调调用）。
    /// 设置新 store 后立即重建行集合并启动统计定时器；设为 null 则清空。
    /// 订阅 store.Changed：配置热重载（Rebuild）后 store 引用不变但内容变了，
    /// 绑定无法感知，靠本事件自动重建行集合。
    /// </summary>
    public void Attach(VariableStore? store)
    {
        // 解绑旧 store 的事件订阅，避免泄漏
        if (_store is not null)
            _store.Changed -= OnStoreChanged;
        _store = store;
        if (store is not null)
            store.Changed += OnStoreChanged;
        Reload();
        if (store is not null && !_statsTimer.Enabled)
            _statsTimer.Start();
        else if (store is null && _statsTimer.Enabled)
            _statsTimer.Stop();
    }

    /// <summary>store 内容变更（Register/Rebuild/Clear）后重建行集合。
    /// Changed 事件可能在任意线程触发（如配置热重载在后台线程），
    /// 而 Reload 操作 ObservableCollection 必须在 UI 线程，故 Marshal。</summary>
    private void OnStoreChanged(object? sender, EventArgs e)
    {
        if (System.Windows.Application.Current is { } app)
            app.Dispatcher.BeginInvoke(new Action(Reload));
        else
            Reload();   // 非 WPF 上下文（如单元测试）直接执行
    }

    /// <summary>设置过滤器（项目层注入筛选条件）。变更后立即重建行集合。</summary>
    public void SetFilter(Func<LiveVariable, bool>? filter)
    {
        _filter = filter;
        Reload();
    }

    /// <summary>
    /// 设置设备键过滤（框架级通用能力）。非空时仅显示该设备的变量。
    /// 与 Filter 叠加（AND 语义）：两者都满足才显示。设为 null/空清除设备过滤。
    /// 这把"按设备过滤"下沉为框架一等能力，项目层只需传字符串，无需各自写 Lambda。
    /// </summary>
    public void SetDeviceKey(string? deviceKey)
    {
        _deviceKey = string.IsNullOrEmpty(deviceKey) ? null : deviceKey;
        Reload();
    }

    /// <summary>重建行集合：从 store 拉取全部变量，经 DeviceKey + Filter 过滤后填入。</summary>
    /// <remarks>
    /// 过滤叠加（AND）：DeviceKey 非空时先按设备过滤，再应用通用 Filter。
    /// 用 store.All.Values（浅拷贝快照，值引用共享）——一次性建表，之后靠 INPC 自动刷新值，无需重拉。
    /// </remarks>
    public void Reload()
    {
        Variables.Clear();
        if (_store is null)
        {
            RefreshStats();
            return;
        }
        var filter = _filter;
        var deviceKey = _deviceKey;   // 局部捕获，避免闭包读字段
        foreach (var lv in _store.All.Values)
        {
            // 设备键过滤（大小写不敏感，与 VariableStore 的 KeyComparer 一致）
            if (deviceKey is not null &&
                !string.Equals(lv.DeviceKey, deviceKey, StringComparison.OrdinalIgnoreCase))
                continue;
            if (filter is null || filter(lv))
                Variables.Add(lv);
        }
        RefreshStats();
    }

    /// <summary>用 ForEach（零分配锁内回调）统计质量分布。</summary>
    private void RefreshStats()
    {
        var store = _store;
        if (store is null)
        {
            TotalCount = GoodCount = BadCount = WaitingCount = 0;
            return;
        }
        int total = 0, good = 0, bad = 0, waiting = 0;
        // ForEach 在读锁内枚举，零分配（不拷贝字典）。统计全部变量，不受 Filter 影响
        // （Filter 只决定 DataGrid 显示哪些行；统计反映整表质量分布）。
        store.ForEach(lv =>
        {
            total++;
            switch (lv.Quality)
            {
                case VariableQuality.Good: good++; break;
                case VariableQuality.Bad: bad++; break;
                default: waiting++; break;
            }
        });
        TotalCount = total;
        GoodCount = good;
        BadCount = bad;
        WaitingCount = waiting;
    }

    public void Dispose()
    {
        if (_store is not null)
            _store.Changed -= OnStoreChanged;
        _statsTimer.Stop();
        _statsTimer.Dispose();
    }
}
