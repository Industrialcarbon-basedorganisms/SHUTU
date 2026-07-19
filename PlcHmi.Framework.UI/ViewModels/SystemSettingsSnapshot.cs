namespace PlcHmi.Framework.UI.ViewModels;

// ============================================================================
//  系统设置快照 POCO 模型 —— 框架层与宿主之间的数据边界。
//  宿主加载当前配置填充后交给框架层 VM 显示；
//  VM 编辑后的新值通过同名 DTO 回传给宿主持久化。
// ============================================================================

/// <summary>
/// 系统设置快照（双向：Load 时宿主填充给 VM，Save 时 VM 回传给宿主）。
/// </summary>
public sealed class SystemSettingsSnapshot
{
    // ===== 数值去抖 =====
    /// <summary>相对量级阈值（与新值成正比，吸收模拟量末位抖动）。</summary>
    public double RelativeEpsilon { get; set; } = 1e-5;

    /// <summary>绝对地板阈值（新值接近 0 时生效，避免漏报小信号）。</summary>
    public double AbsoluteEpsilon { get; set; } = 1e-6;

    // ===== 报警系统 =====
    /// <summary>历史记录保留天数（0=不自动清理）。</summary>
    public int AlarmHistoryRetentionDays { get; set; } = 30;

    /// <summary>活跃报警列表最大显示条数上限。</summary>
    public int AlarmMaxActiveDisplay { get; set; } = 1000;

    // ===== 日志 =====
    /// <summary>日志文件保留天数（滚动清理）。</summary>
    public int LogRetentionDays { get; set; } = 14;

    // ===== UI =====
    /// <summary>UI 状态刷新周期（毫秒，如状态栏/诊断页的刷新频率）。</summary>
    public int UiRefreshIntervalMs { get; set; } = 1000;
}
