using System.Collections.ObjectModel;
using System.Windows;
using PlcHmi.Framework.Runtime.Alarming;
using Prism.Mvvm;

namespace PlcHmi.Framework.UI.ViewModels;

/// <summary>
/// 报警列表 ViewModel —— 框架级可复用组件。
///
/// 数据流：
///   AlarmTracker.AlarmRaised（PLC 轮询线程）
///     → Dispatcher.BeginInvoke marshal 到 UI 线程
///       → ActiveAlarms.Insert(0, evt)（活跃列表顶部插入最新）
///   AlarmTracker.AlarmCleared（PLC 轮询线程）
///     → Dispatcher.BeginInvoke → 从 ActiveAlarms 移除 + History.Insert(0, evt)
///   初始化：GetActiveAlarms() 加载当前活跃快照 + QueryRecentHistory(200) 加载历史
///
/// 线程模型（重要）：
///   AlarmRaised/Cleared 在 PLC 轮询线程触发，ObservableCollection 只能在创建它的线程
///   （UI 线程）修改。所有集合操作必须经 Dispatcher.BeginInvoke marshal。
///   AlarmEvent 自身实现 INPC，State 从 Active→Cleared 时通知 UI 自动刷新（无需 VM 中转）。
///
/// 性能设计：
///   活跃报警的增删查用 _activeByKey 字典 O(1) 定位，不线性遍历 ObservableCollection。
///   AlarmTracker 内部已做去重（同一 Key 不重复 Raise），此处字典是防御性二次校验。
/// </summary>
public sealed class AlarmViewModel : BindableBase, IDisposable
{
    private readonly AlarmTracker _tracker;
    private bool _disposed;

    /// <summary>活跃报警列表（State==Active）。新触发的插入顶部。</summary>
    public ObservableCollection<AlarmEvent> ActiveAlarms { get; } = new();

    /// <summary>历史报警列表（含已恢复）。最近 N 条，按时间降序。</summary>
    public ObservableCollection<AlarmEvent> HistoryAlarms { get; } = new();

    /// <summary>
    /// 活跃报警 Key → AlarmEvent 的快速索引（O(1) 查找/移除）。
    /// 仅在 UI 线程操作（与 ActiveAlarms 同步），无需额外加锁。
    /// </summary>
    private readonly Dictionary<string, AlarmEvent> _activeByKey = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>标题（页面顶部显示）。</summary>
    public string Title
    {
        get => _title;
        set => SetProperty(ref _title, value);
    }
    private string _title = string.Empty;

    public AlarmViewModel(AlarmTracker tracker)
    {
        _tracker = tracker;
        _tracker.AlarmRaised += OnAlarmRaised;
        _tracker.AlarmCleared += OnAlarmCleared;

        // 初始化加载：当前活跃快照 + 最近 200 条历史
        LoadInitialData();
    }

    /// <summary>
    /// 初始数据加载。在构造时同步执行（此时通常在 UI 线程，因为是 View 创建 VM）。
    /// 如果构造时不在 UI 线程，ObservableCollection 的初始化会抛异常——但本框架的
    /// VM 都由 View 的依赖属性回调创建，始终在 UI 线程。
    /// </summary>
    private void LoadInitialData()
    {
        // 活跃报警：按触发时间降序（最新的在前）
        foreach (var evt in _tracker.GetActiveAlarms().OrderByDescending(e => e.RaisedUtc))
        {
            ActiveAlarms.Add(evt);
            _activeByKey[evt.Key] = evt;
        }

        // 历史：最近 200 条，已是降序
        foreach (var evt in _tracker.QueryRecentHistory(200))
            HistoryAlarms.Add(evt);
    }

    /// <summary>报警触发回调（PLC 轮询线程）→ marshal 到 UI 线程。</summary>
    private void OnAlarmRaised(object? sender, AlarmEvent evt)
    {
        if (_disposed) return;
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            // 去重：字典 O(1) 查找（AlarmTracker 内部已去重，此处是防御性二次校验）
            if (_activeByKey.TryAdd(evt.Key, evt))
                ActiveAlarms.Insert(0, evt);
            if (HistoryAlarms.Count == 0 || HistoryAlarms[0].Key != evt.Key)
            {
                HistoryAlarms.Insert(0, evt);
                if (HistoryAlarms.Count > 500) HistoryAlarms.RemoveAt(HistoryAlarms.Count - 1);
            }
        });
    }

    /// <summary>报警恢复回调（PLC 轮询线程）→ marshal 到 UI 线程。</summary>
    private void OnAlarmCleared(object? sender, AlarmEvent evt)
    {
        if (_disposed) return;
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            // 字典 O(1) 移除（AlarmEvent.State 已被 Tracker 设为 Cleared，INPC 自动通知 UI）
            if (_activeByKey.Remove(evt.Key, out var existing))
                ActiveAlarms.Remove(existing);
            // 历史列表中该事件的 State 已由 Tracker 更新（同一对象引用），INPC 自动刷新
        });
    }

    /// <summary>
    /// 手动刷新历史（如用户点击"刷新历史"按钮）。
    /// SQLite 查询在后台线程执行（避免大数据库时 UI 卡顿），结果回 UI 线程替换集合。
    /// </summary>
    public async void RefreshHistory()
    {
        if (_disposed) return;
        // DB 查询放后台线程，避免磁盘 IO 阻塞 UI
        var records = await Task.Run(() => _tracker.QueryRecentHistory(200)).ConfigureAwait(true);
        if (_disposed) return;
        // ConfigureAwait(true) 保留同步上下文（WPF Dispatcher），可直接操作集合
        HistoryAlarms.Clear();
        foreach (var evt in records)
            HistoryAlarms.Add(evt);
    }

    /// <summary>
    /// 清空活跃列表中已恢复的条目（UI 手动整理操作）。
    /// 必须在 UI 线程调用（ObservableCollection 限制）。
    /// </summary>
    public void ClearRecovered()
    {
        // 过滤出已恢复的（State==Cleared）条目，取快照避免在枚举中修改集合
        List<AlarmEvent>? recovered = null;
        foreach (var evt in ActiveAlarms)
        {
            if (evt.State == AlarmState.Cleared)
                (recovered ??= new List<AlarmEvent>()).Add(evt);
        }
        if (recovered is null) return;
        foreach (var evt in recovered)
        {
            ActiveAlarms.Remove(evt);
            _activeByKey.Remove(evt.Key);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _tracker.AlarmRaised -= OnAlarmRaised;
        _tracker.AlarmCleared -= OnAlarmCleared;
    }
}
