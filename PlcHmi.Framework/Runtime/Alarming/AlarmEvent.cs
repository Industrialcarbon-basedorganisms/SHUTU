using System.ComponentModel;
using System.Runtime.CompilerServices;
using SqlSugar;

namespace PlcHmi.Framework.Runtime.Alarming;

// ============================================================================
//  报警事件记录 —— 既是内存对象（UI 绑定）又是数据库实体（SqlSugar 持久化）。
//
//  设计：实现 INotifyPropertyChanged，状态从 Active→Cleared 时通知 UI 自动刷新。
//  SqlSugar 按属性读写，DB 加载时触发 INPC 无害（此时无 UI 订阅）。
//
//  持久化策略：每次报警触发/恢复都落库（异步，不阻塞 PLC 轮询线程）。
//  历史查询从 SQLite 读，进程重启后报警历史仍在（开箱即用）。
// ============================================================================

/// <summary>
/// 一条报警事件：从触发到恢复的完整记录。
/// 同时作为 UI 绑定对象（INPC）和 SqlSugar 数据库实体（[SugarTable]）。
/// </summary>
[SugarTable("AlarmEvent")]
public sealed class AlarmEvent : INotifyPropertyChanged
{
    private AlarmState _state = AlarmState.Active;
    private DateTime? _clearedUtc;

    /// <summary>主键（自增）。0 表示尚未落库的新事件。
    /// SQLite 要求自增主键列类型为 INTEGER，故显式指定 ColumnDataType。</summary>
    [SugarColumn(IsPrimaryKey = true, IsIdentity = true, ColumnDataType = "INTEGER")]
    public long Id { get; set; }

    /// <summary>变量键（"设备名.变量名"，如 "TankA.高报警状态"）。</summary>
    [SugarColumn(Length = 200)]
    public string Key { get; set; } = string.Empty;

    /// <summary>设备显示名（如 "R2005A罐子"）。</summary>
    [SugarColumn(Length = 100)]
    public string DeviceName { get; set; } = string.Empty;

    /// <summary>报警点名（如 "高报警状态"）。</summary>
    [SugarColumn(Length = 100)]
    public string Name { get; set; } = string.Empty;

    /// <summary>报警描述（如 "温度超高"，默认用变量 Comment 或 Name）。</summary>
    [SugarColumn(Length = 200)]
    public string Message { get; set; } = string.Empty;

    /// <summary>触发时间（UTC）。上升沿时刻。</summary>
    public DateTime RaisedUtc { get; set; }

    /// <summary>恢复时间（UTC）。下降沿时刻；null=仍活跃。</summary>
    [SugarColumn(IsNullable = true)]
    public DateTime? ClearedUtc
    {
        get => _clearedUtc;
        set
        {
            if (_clearedUtc != value)
            {
                _clearedUtc = value;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>当前状态（Active 活跃 / Cleared 已恢复）。变化通知 UI。</summary>
    public AlarmState State
    {
        get => _state;
        set
        {
            if (_state != value)
            {
                _state = value;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>严重度（默认 Warning；本批统一，项目层后续可覆盖）。</summary>
    public AlarmSeverity Severity { get; set; } = AlarmSeverity.Warning;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
