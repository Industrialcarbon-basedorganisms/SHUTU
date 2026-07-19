namespace PlcHmi.Framework.Runtime.Alarming;

// ============================================================================
//  报警追踪器配置 —— 开箱即用，全部有合理默认值，无需手动设置即可工作。
// ============================================================================

/// <summary>
/// AlarmTracker 的可配置项。所有字段有默认值，开箱即用；
/// 现场需要调整时（如改数据库路径、延长保留期）覆盖对应字段即可。
/// </summary>
public sealed class AlarmTrackerOptions
{
    /// <summary>
    /// SQLite 数据库文件路径。默认程序目录下 alarms.db。
    /// 报警历史持久化于此文件，进程重启后报警记录仍在。
    /// </summary>
    public string DbPath { get; set; } = Path.Combine(AppContext.BaseDirectory, "alarms.db");

    /// <summary>
    /// 历史记录保留天数。超过此天数的已恢复报警自动清理（防数据库无限增长）。
    /// 默认 30 天。0 = 不自动清理（不推荐，长期运行会膨胀）。
    /// </summary>
    public int HistoryRetentionDays { get; set; } = 30;

    /// <summary>
    /// 活跃报警列表（ActiveAlarms）的最大显示条数上限。
    /// 防止异常情况（如大量报警同时触发）压垮 UI。默认 1000。
    /// 超出的仍会落库，只是不从 ActiveAlarms 集合枚举。
    /// </summary>
    public int MaxActiveDisplay { get; set; } = 1000;

    /// <summary>默认配置单例（开箱即用，全默认值）。</summary>
    public static readonly AlarmTrackerOptions Default = new();
}
