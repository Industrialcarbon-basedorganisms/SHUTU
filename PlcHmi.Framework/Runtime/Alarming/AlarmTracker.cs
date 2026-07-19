using System.ComponentModel;
using SqlSugar;

namespace PlcHmi.Framework.Runtime.Alarming;

// ============================================================================
//  AlarmTracker —— 框架级报警聚合核心（开箱即用）。
//
//  职责：
//    1) 扫描 VariableStore 中 Semantic==Alarm 且 VarType==Bool 的变量
//    2) 订阅其 PropertyChanged，检测 BoolValue 边沿：
//       - 上升沿（false→true）→ 报警触发：进活跃集合 + 异步落库 + 发 AlarmRaised
//       - 下降沿（true→false）→ 报警恢复：标记 Cleared + 异步落库 + 发 AlarmCleared
//    3) 维护线程安全的活跃报警字典（GetActiveAlarms 返回快照）
//    4) 报警历史持久化到 SQLite（SqlSugar），进程重启后历史仍在
//    5) 定时清理超过保留期的历史记录
//
//  线程模型（重要）：边沿回调在 PLC 轮询线程触发，本类只维护线程安全字典 + 发事件，
//  不操作 UI 绑定集合（ObservableCollection 是 UI 层职责，且 PlcHmi.Framework 是
//  net10.0 非 windows，不能引 WPF Dispatcher）。UI 消费方订阅 AlarmRaised/Cleared 后
//  须自行 marshal 到 UI 线程维护自己的绑定集合。
//
//  开箱即用：new AlarmTracker(options) → 自动建库建表/检测边沿/持久化/清理。
//  Attach(store) 后开始追踪；配置热重载（store.Changed）后自动重扫报警变量。
//
//  线程模型：PropertyChanged / store.Changed 在 PLC 轮询线程触发；
//  集合操作加锁；落库用 Task.Run 异步（不阻塞轮询）；
//  事件回调由订阅者自行 marshal 到 UI 线程。
// ============================================================================

/// <summary>
/// 报警追踪器：监听报警变量边沿，维护活跃集合 + 持久化历史。
/// 框架级核心组件，开箱即用（含 SQLite 持久化）。
/// </summary>
public sealed class AlarmTracker : IDisposable
{
    private readonly AlarmTrackerOptions _options;
    private readonly ISqlSugarClient _db;
    private readonly object _lock = new();
    private readonly System.Timers.Timer _cleanupTimer;

    // 活跃报警集合：Key → AlarmEvent（线程安全字典，锁保护）。
    // 框架层不维护 UI 绑定集合（ObservableCollection 是 UI 层职责）。
    // UI 消费方订阅 AlarmRaised/Cleared 事件，自行 marshal 到 UI 线程维护绑定集合。
    private readonly Dictionary<string, AlarmEvent> _activeByKey = new(StringComparer.OrdinalIgnoreCase);
    private VariableStore? _store;

    // 已订阅的报警变量 → 回调委托（解绑时用）
    private readonly Dictionary<LiveVariable, PropertyChangedEventHandler> _subscriptions = new();

    /// <summary>报警触发事件（上升沿）。PLC 轮询线程触发，UI 订阅须自行 marshal 到 UI 线程。</summary>
    public event EventHandler<AlarmEvent>? AlarmRaised;

    /// <summary>报警恢复事件（下降沿）。</summary>
    public event EventHandler<AlarmEvent>? AlarmCleared;

    /// <summary>落库/更新失败时回调（可选），供上层 UI 上报报警数据持久化异常。</summary>
    public Action<Exception>? OnPersistenceError { get; set; }

    /// <summary>
    /// 获取当前活跃报警的快照（线程安全，锁内拷贝）。
    /// UI 层应订阅 AlarmRaised/Cleared 事件维护自己的 ObservableCollection（在 UI 线程），
    /// 而非高频轮询本方法。本方法供一次性快照（如初始化加载）。
    /// </summary>
    public IReadOnlyList<AlarmEvent> GetActiveAlarms()
    {
        lock (_lock) return _activeByKey.Values.ToList();
    }

    /// <summary>当前活跃报警数（零分配，锁内读）。</summary>
    public int ActiveCount
    {
        get { lock (_lock) return _activeByKey.Count; }
    }

    public AlarmTracker(AlarmTrackerOptions? options = null)
    {
        _options = options ?? AlarmTrackerOptions.Default;

        // SqlSugar SQLite 客户端（CodeFirst 自动建表）。
        // 用 SqlSugarClient（非 Scope）：落库在轮询线程，普通 Client 线程安全可控。
        _db = new SqlSugarClient(new ConnectionConfig
        {
            ConnectionString = $"DataSource={_options.DbPath}",
            DbType = DbType.Sqlite,
            IsAutoCloseConnection = true,
            InitKeyType = InitKeyType.Attribute,
        });
        _db.CodeFirst.InitTables(typeof(AlarmEvent));

        // 启动时清理一次过期记录，之后每 6 小时清理一次
        CleanupExpired();
        _cleanupTimer = new System.Timers.Timer(TimeSpan.FromHours(6)) { AutoReset = true };
        _cleanupTimer.Elapsed += (_, _) => CleanupExpired();
        _cleanupTimer.Start();
    }

    /// <summary>
    /// 绑定变量表，开始追踪报警。
    /// 扫描 Semantic==Alarm 且 Bool 的变量，订阅其 PropertyChanged；
    /// 同时订阅 store.Changed，配置热重载后自动重扫。
    /// </summary>
    public void Attach(VariableStore store)
    {
        Detach();
        _store = store;
        store.Changed += OnStoreChanged;
        ScanAndSubscribe();
        // 初次扫描时，对已经处于激活态（BoolValue=true）的报警补触发
        ReconcileInitialActive();
    }

    /// <summary>解绑：取消所有订阅，清空活跃集合（不删库）。</summary>
    public void Detach()
    {
        if (_store is not null)
        {
            _store.Changed -= OnStoreChanged;
            _store = null;
        }
        UnsubscribeAll();
        lock (_lock) _activeByKey.Clear();
    }

    /// <summary>store 结构变更（配置热重载）后重扫报警变量。</summary>
    private void OnStoreChanged(object? sender, EventArgs e)
    {
        UnsubscribeAll();
        // 旧变量可能已 Dispose，从活跃集合移除对应的
        lock (_lock)
        {
            // 保留活跃记录（仍落库未恢复），但重扫后若变量仍在则重新匹配
        }
        ScanAndSubscribe();
        ReconcileInitialActive();
    }

    /// <summary>扫描 store 中所有报警变量（Semantic==Alarm && Bool），订阅 PropertyChanged。</summary>
    private void ScanAndSubscribe()
    {
        var store = _store;
        if (store is null) return;
        store.ForEach(lv =>
        {
            if (lv.Semantic != PointSemantic.Alarm) return;
            if (lv.VarType != VariableType.Bool) return;   // 本批只跟踪 Bool 报警位
            var handler = new PropertyChangedEventHandler((s, e) => OnVariableChanged(s as LiveVariable, e.PropertyName));
            lv.PropertyChanged += handler;
            _subscriptions[lv] = handler;
        });
    }

    /// <summary>取消所有已订阅的 PropertyChanged。</summary>
    private void UnsubscribeAll()
    {
        foreach (var (lv, handler) in _subscriptions)
            lv.PropertyChanged -= handler;
        _subscriptions.Clear();
    }

    /// <summary>变量属性变化回调：过滤 BoolValue，做边沿检测。</summary>
    private void OnVariableChanged(LiveVariable? lv, string? propName)
    {
        if (lv is null) return;
        if (propName != nameof(LiveVariable.BoolValue)) return;

        // 越界/通信故障时 Quality=Bad，此时 BoolValue 不可信，不触发报警边沿
        if (lv.Quality == VariableQuality.Bad) return;

        if (lv.BoolValue)
            RaiseAlarm(lv);
        else
            ClearAlarm(lv);
    }

    /// <summary>报警触发（上升沿）：创建 AlarmEvent，进活跃集合 + 异步落库 + 发事件。</summary>
    private void RaiseAlarm(LiveVariable lv)
    {
        var evt = new AlarmEvent
        {
            Key = lv.Key,
            DeviceName = lv.DeviceName,
            Name = lv.Name,
            Message = lv.Comment ?? lv.Name,
            RaisedUtc = DateTime.UtcNow,
            State = AlarmState.Active,
            Severity = ResolveSeverity(lv),
        };

        lock (_lock)
        {
            // 同一报警重复触发（去抖/抖动）不重复入队
            if (_activeByKey.ContainsKey(lv.Key)) return;
            _activeByKey[lv.Key] = evt;
        }

        // 同步落库（报警边沿是低频事件：十几个 Bool 报警位的状态翻转，开销可接受）。
        // 不改异步——异步落库的 Id 回填竞态（恢复时 Id 可能还没就绪）比同步开销更难处理。
        // ExecuteReturnIdentity 返回自增 Id 但不回填实体，需手动赋值，后续恢复按主键更新。
        try { evt.Id = _db.Insertable(evt).ExecuteReturnIdentity(); }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine($"[AlarmTracker] 落库失败: {ex.Message}"); OnPersistenceError?.Invoke(ex); }

        AlarmRaised?.Invoke(this, evt);
    }

    /// <summary>报警恢复（下降沿）：标记 Cleared + 异步落库更新 + 发事件。</summary>
    private void ClearAlarm(LiveVariable lv)
    {
        AlarmEvent? evt;
        lock (_lock)
        {
            if (!_activeByKey.Remove(lv.Key, out evt)) return;
        }

        evt.ClearedUtc = DateTime.UtcNow;
        evt.State = AlarmState.Cleared;

        // 同步更新落库（恢复同样是低频事件；同步保证查询即时一致）。
        // UpdateColumns 显式指定要更新的列，避免 SqlSugar 默认跳过某些列的歧义。
        try
        {
            _db.Updateable(evt)
               .UpdateColumns(a => new { a.State, a.ClearedUtc })
               .ExecuteCommand();
        }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine($"[AlarmTracker] 更新落库失败: {ex.Message}"); OnPersistenceError?.Invoke(ex); }

        AlarmCleared?.Invoke(this, evt);
    }

    /// <summary>
    /// 解析报警严重度。本批默认 Warning；项目层可注入 SeverityResolver 委托按变量特征返回分级。
    /// 例：按 Tag/名称把"温度超高"标 Critical，"一般提示"标 Info。
    /// </summary>
    private AlarmSeverity ResolveSeverity(LiveVariable lv)
        => _severityResolver?.Invoke(lv) ?? AlarmSeverity.Warning;

    /// <summary>严重度解析委托（项目层注入）。null=统一 Warning。</summary>
    private Func<LiveVariable, AlarmSeverity>? _severityResolver;

    /// <summary>注入严重度解析器（项目层按变量特征返回分级）。不注入则统一 Warning。</summary>
    public void SetSeverityResolver(Func<LiveVariable, AlarmSeverity> resolver)
        => _severityResolver = resolver;

    /// <summary>
    /// 初次扫描/热重载后，对已处于激活态（BoolValue=true）的报警补触发。
    /// 场景：Tracker 在报警已发生后才 Attach，需补登记这些已激活的报警。
    /// </summary>
    private void ReconcileInitialActive()
    {
        var store = _store;
        if (store is null) return;
        foreach (var (lv, _) in _subscriptions)
        {
            if (lv.Quality == VariableQuality.Good && lv.BoolValue)
                RaiseAlarm(lv);
        }
    }


    /// <summary>
    /// 查询历史报警记录（从 SQLite）。按触发时间降序。
    /// </summary>
    public List<AlarmEvent> QueryHistory(DateTime fromUtc, DateTime toUtc)
        => _db.Queryable<AlarmEvent>()
              .Where(a => a.RaisedUtc >= fromUtc && a.RaisedUtc <= toUtc)
              .OrderBy(a => a.RaisedUtc, OrderByType.Desc)
              .ToList();

    /// <summary>查询全部历史（最近 N 条，默认 200）。</summary>
    public List<AlarmEvent> QueryRecentHistory(int top = 200)
        => _db.Queryable<AlarmEvent>()
              .OrderBy(a => a.RaisedUtc, OrderByType.Desc)
              .Take(top)
              .ToList();

    /// <summary>清理超过保留期的已恢复报警记录。</summary>
    private void CleanupExpired()
    {
        if (_options.HistoryRetentionDays <= 0) return;
        try
        {
            var cutoff = DateTime.UtcNow.AddDays(-_options.HistoryRetentionDays);
            _db.Deleteable<AlarmEvent>()
               .Where(a => a.State == AlarmState.Cleared && a.ClearedUtc < cutoff)
               .ExecuteCommand();
        }
        catch { /* 清理失败不阻断运行 */ }
    }

    public void Dispose()
    {
        _cleanupTimer.Stop();
        _cleanupTimer.Dispose();
        Detach();
        _db.Dispose();
    }
}
