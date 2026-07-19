using PlcHmi.Framework.Hmi;

namespace PlcHmi.Framework.Runtime;

// ============================================================================
//  变量注册表（通用框架核心）——不含项目专属逻辑，不依赖具体设备枚举。
//  职责：维护全部 LiveVariable 的注册表，提供按 Key 查询、按设备(deviceKey 字符串)/语义筛选。
//  页面绑定通过 Key（"设备名.变量名"）从本表查询变量对象。
//
//  设备归属用 string（LiveVariable.DeviceKey），而非项目专属枚举——
//  这是本框架可跨项目复用的关键：调用方传任意字符串作为设备键（如 DeviceId.ToString()）。
//
//  读路径分层（按分配成本与频率）：
//   - 零分配高频：Get/TryGet（单点查询）、Count、ForEach（锁内回调枚举）
//   - O(n) 拷贝低频：All/ByDevice/OfDevice（快照，锁外安全枚举）
// ============================================================================

/// <summary>
/// 全局变量注册表。导入配置后注册全部变量；PLC 来帧后批量更新全部变量值。
/// 既是运行时数据容器，也是页面绑定的查询入口。
/// </summary>
/// <remarks>
/// 线程安全：注册表结构（增删）用 ReaderWriterLockSlim 保护。
///  - 读路径（Get/TryGet/ForEach/OfDevice/All/UpdateAll）：高频，持读锁；
///  - 写路径（Register/Clear/BuildInto 重建）：低频（仅导入/热重载），持写锁。
/// 这样 PLC 来帧线程的 UpdateAll 与 UI 线程的热重载重建可安全并发，
/// 否则 Dictionary 被并发枚举/修改会抛 InvalidOperationException。
/// 单个 LiveVariable 的值更新自身是线程安全的（见 LiveVariable.UpdateValue）。
///
/// 快照语义：All/ByDevice/OfDevice 返回的是**浅拷贝副本**（值引用共享，即同一个
/// LiveVariable 对象），而非底层活字典。这样调用方在锁外枚举时，即便并发的
/// Rebuild 清空了底层字典，副本仍完整可枚举，不会抛「集合已修改」。
/// 副本内的 LiveVariable 引用是共享的——这正是绑定所需（要拿到的对象继续被 UpdateAll 刷新）。
/// 需要统计计数时用 Count（锁内读字段，零分配），避免为读一个数字而拷贝整表。
/// </remarks>
public sealed class VariableStore : IDisposable
{
    /// <summary>无设备归属变量的默认设备名（取自当前 Localizer，默认"全局"）。</summary>
    public static string GlobalDeviceName => LiveVariableLocalizer.Current.GlobalDeviceName;

    // 键比较器：大小写不敏感（OrdinalIgnoreCase）。工业系统设备名/变量名大小写常不一致
    // （PLC 标签 TankA/tankA/TANKA 应指向同一变量），统一忽略大小写更友好且防拼写歧义。
    // _byKey 用变量键（"设备名.变量名"），_byDevice 用设备键，两者一致采用本比较器。
    private static readonly StringComparer KeyComparer = StringComparer.OrdinalIgnoreCase;
    private readonly Dictionary<string, LiveVariable> _byKey = new(KeyComparer);
    private readonly Dictionary<string, List<LiveVariable>> _byDevice = new(KeyComparer);
    private readonly ReaderWriterLockSlim _lock = new();

    private bool _disposed;

    /// <summary>
    /// 注册表结构变更事件（Register/Rebuild/Clear 后触发；UpdateAll 不触发，因值刷新高频）。
    /// 供 UI 组件（如变量监视表）在配置热重载后自动重建行集合——store 引用不变但内容变了，
    /// 绑定无法感知，靠本事件通知。事件在写锁释放后触发（避免订阅者回调里访问 store 死锁）。
    /// </summary>
    public event EventHandler? Changed;

    /// <summary>已注册变量数（锁内读字段，零分配；优于 All.Count 那样拷贝整表）。</summary>
    public int Count
    {
        get
        {
            _lock.EnterReadLock();
            try { return _byKey.Count; }
            finally { _lock.ExitReadLock(); }
        }
    }

    /// <summary>
    /// 全部变量的**浅拷贝快照**（按 Key 索引，值引用共享）。
    /// </summary>
    /// <remarks>
    /// ⚠ <b>O(n) 分配</b>：每次调用拷贝整个字典。上万变量下勿高频调用（如在每帧轮询循环中调用会产生严重 GC 压力）。
    /// 仅供低频读取（统计、一次性绑定）；枚举安全，可与并发 Rebuild 共存。
    /// 高频场景请用 <see cref="ForEach"/>（零分配锁内回调）或 <see cref="Get"/>/<see cref="TryGet"/>（单点查询）。
    /// 返回的是副本，对它的修改不影响注册表。
    /// </remarks>
    public IReadOnlyDictionary<string, LiveVariable> All
    {
        get
        {
            _lock.EnterReadLock();
                try { return new Dictionary<string, LiveVariable>(_byKey, KeyComparer); }
            finally { _lock.ExitReadLock(); }
        }
    }

    /// <summary>
    /// 按设备(deviceKey)分组的变量**浅拷贝快照**（列表也是新拷贝，值引用共享）。
    /// <para>⚠ <b>O(n) 分配</b>：拷贝全部设备分组的全部列表。低频使用。</para>
    /// </summary>
    public IReadOnlyDictionary<string, List<LiveVariable>> ByDevice
    {
        get
        {
            _lock.EnterReadLock();
            try
            {
                var copy = new Dictionary<string, List<LiveVariable>>(_byDevice.Count, KeyComparer);
                foreach (var (k, v) in _byDevice)
                    copy[k] = new List<LiveVariable>(v);
                return copy;
            }
            finally { _lock.ExitReadLock(); }
        }
    }

    /// <summary>注册一个变量。调用方（如 VariableStoreBuilder）把导入的点位配置
    /// 转换为 LiveVariable 后逐个注册。deviceKey 为任意字符串（调用方决定其含义）。</summary>
    public void Register(LiveVariable variable)
    {
        _lock.EnterWriteLock();
        try
        {
            ThrowIfDisposed();
            if (_byKey.ContainsKey(variable.Key)) return;   // 去重
            _byKey[variable.Key] = variable;
            if (variable.DeviceKey is { } dk)
            {
                if (!_byDevice.TryGetValue(dk, out var list))
                    _byDevice[dk] = list = new();
                list.Add(variable);
            }
        }
        finally { _lock.ExitWriteLock(); }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>按 Key 查询变量（页面绑定的核心入口）。找不到或 key 为 null 返回 null。</summary>
    public LiveVariable? Get(string? key)
    {
        if (key is null) return null;   // 防御：绑定扩展未设置 Key 时传入 null
        _lock.EnterReadLock();
        try
        {
            ThrowIfDisposed();
            return _byKey.TryGetValue(key, out var v) ? v : null;
        }
        finally { _lock.ExitReadLock(); }
    }

    /// <summary>
    /// 按 Key 查询变量（零分配，避免 out 参数装箱）。找到返回 true 并通过 <paramref name="variable"/> 返回。
    /// 适合高频路径（如批量查询），优于 <see cref="Get"/> 的 nullable 返回。
    /// </summary>
    public bool TryGet(string? key, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out LiveVariable variable)
    {
        if (key is null)
        {
            variable = null;
            return false;
        }
        _lock.EnterReadLock();
        try
        {
            ThrowIfDisposed();
            return _byKey.TryGetValue(key, out variable!);
        }
        finally { _lock.ExitReadLock(); }
    }

    /// <summary>按 Key 查询，找不到抛异常（用于调试时发现绑定错误）。</summary>
    public LiveVariable Require(string key) =>
        Get(key) ?? throw new KeyNotFoundException($"变量 '{key}' 未注册（请检查导入配置或页面绑定）");

    /// <summary>
    /// 在读锁内对每个变量执行回调（零分配枚举，适合扫描全部变量）。
    /// </summary>
    /// <param name="action">对每个变量执行的回调。<b>回调在锁内执行，必须快速返回，不得阻塞或调用本类的写方法（否则死锁）。</b>
    /// 若回调需要调用 Register/Rebuild/Clear 等写方法，应改为先用 ForEach 收集引用，退出锁后再执行写操作。
    /// ReaderWriterLockSlim 不支持从读锁升级到写锁（递归升级会抛异常），在回调内调用写方法会死锁。</param>
    /// <remarks>
    /// 专为高频路径设计（如每帧扫描全部变量做统计/筛选）：相比 <see cref="All"/> 的 O(n) 字典拷贝，
    /// 本方法零分配，直接在锁内遍历底层字典。回调拿到的是 LiveVariable 引用本身（会继续被 UpdateAll 刷新）。
    /// </remarks>
    public void ForEach(Action<LiveVariable> action)
    {
        if (action is null) return;
        _lock.EnterReadLock();
        try
        {
            ThrowIfDisposed();
            foreach (var lv in _byKey.Values)
                action(lv);
        }
        finally { _lock.ExitReadLock(); }
    }

    /// <summary>
    /// <b>锁外</b>对每个变量执行回调：先在读锁内拷贝一份变量引用快照，释放锁后再逐个回调。
    /// </summary>
    /// <param name="action">对每个变量执行的回调。<b>回调在锁外执行，可安全调用本类的写方法（Register/Rebuild/Clear）或阻塞 IO。</b></param>
    /// <remarks>
    /// 与 <see cref="ForEach"/> 的取舍：
    ///  - <see cref="ForEach"/>：锁内回调，零分配，但回调<b>不得</b>调用写方法（读锁→写锁递归升级会死锁）；
    ///  - <b>本方法</b>：锁外回调，回调可任意调用写方法/阻塞，代价是一次 O(n) 引用拷贝 + 回调期间可能错过并发 Rebuild。
    /// 适合回调需要触发配置变更或 IO 的低频场景（如批量导出后重建）。高频路径仍用 <see cref="ForEach"/>。
    /// </remarks>
    public void ForEachSnapshot(Action<LiveVariable> action)
    {
        if (action is null) return;
        List<LiveVariable> snapshot;
        _lock.EnterReadLock();
        try
        {
            ThrowIfDisposed();
            snapshot = new List<LiveVariable>(_byKey.Values.Count);
            snapshot.AddRange(_byKey.Values);
        }
        finally { _lock.ExitReadLock(); }
        // 锁外执行：回调可安全调用写方法，不会死锁
        foreach (var lv in snapshot)
            action(lv);
    }

    /// <summary>批量更新全部变量的值（PLC 来帧后调用）。零子数组分配（span 切片）。</summary>
    public void UpdateAll(byte[] rawBytes)
    {
        _lock.EnterReadLock();
        try
        {
            ThrowIfDisposed();
            var span = (ReadOnlySpan<byte>)rawBytes;
            foreach (var lv in _byKey.Values)
                lv.UpdateValue(span);
        }
        finally { _lock.ExitReadLock(); }
    }

    /// <summary>
    /// 获取某设备的全部变量**浅拷贝快照**（UI 设备页绑定）。
    /// <para>⚠ O(n_device) 分配：仅拷贝该设备列表（非整表），但仍为新 List。枚举安全，可与并发 Rebuild 共存。</para>
    /// </summary>
    public IReadOnlyList<LiveVariable> OfDevice(string deviceKey)
    {
        _lock.EnterReadLock();
        try
        {
            ThrowIfDisposed();
            return _byDevice.TryGetValue(deviceKey, out var list) ? new List<LiveVariable>(list) : Array.Empty<LiveVariable>();
        }
        finally { _lock.ExitReadLock(); }
    }

    /// <summary>
    /// 在写锁保护下批量重建（清空+逐个注册）。供配置热重载时原子替换注册表内容，
    /// 避免「Clear 后、Register 完成前」UpdateAll 枚举到空表或半表。
    /// 被移除的旧变量会调用 Dispose（取消静态事件订阅，防内存泄漏）；保留/新增的不受影响。
    /// </summary>
    public void Rebuild(IEnumerable<LiveVariable> variables)
    {
        // 先快照入参（避免多次枚举），并建立新 Key 集合用于判定哪些旧变量被移除
        var newVars = variables as IList<LiveVariable> ?? variables.ToList();
        var newKeys = new HashSet<string>(newVars.Select(v => v.Key), _byKey.Comparer);

        List<LiveVariable>? toDispose = null;
        _lock.EnterWriteLock();
        try
        {
            ThrowIfDisposed();
            // 收集将被移除的旧变量（Key 不在新集合中），重建后 Dispose
            foreach (var kv in _byKey)
                if (!newKeys.Contains(kv.Key))
                    (toDispose ??= new()).Add(kv.Value);

            _byKey.Clear();
            _byDevice.Clear();
            foreach (var variable in newVars)
            {
                if (_byKey.ContainsKey(variable.Key)) continue;   // 去重
                _byKey[variable.Key] = variable;
                if (variable.DeviceKey is { } dk)
                {
                    if (!_byDevice.TryGetValue(dk, out var list))
                        _byDevice[dk] = list = new();
                    list.Add(variable);
                }
            }
        }
        finally { _lock.ExitWriteLock(); }
        // Dispose 在锁外执行（避免 Dispose 回调内可能的锁竞争），且即使抛异常也不影响重建结果
        if (toDispose is not null)
            foreach (var v in toDispose) v.Dispose();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Clear()
    {
        List<LiveVariable>? toDispose = null;
        _lock.EnterWriteLock();
        try
        {
            ThrowIfDisposed();
            toDispose = _byKey.Values.ToList();
            _byKey.Clear();
            _byDevice.Clear();
        }
        finally { _lock.ExitWriteLock(); }
        if (toDispose is not null)
            foreach (var v in toDispose) v.Dispose();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(VariableStore));
    }

    /// <summary>释放底层 ReaderWriterLockSlim（持有非托管事件句柄，按惯例应释放）。</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _lock.Dispose();
    }
}
