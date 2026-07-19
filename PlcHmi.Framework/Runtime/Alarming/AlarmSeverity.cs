namespace PlcHmi.Framework.Runtime.Alarming;

// ============================================================================
//  报警严重度分级 —— SCADA 标配的报警优先级分类。
//
//  本批：枚举已定义，AlarmEvent 带 Severity 字段，但 Tracker 默认统一标 Warning
//  （框架不自动推断严重度——哪些报警更严重是工艺判断，需要项目层按 Tag/名称覆盖）。
//  后续：项目层可注入 SeverityResolver 按变量特征返回分级。
// ============================================================================

/// <summary>报警严重度（影响 UI 排序、颜色、声音提示）。</summary>
public enum AlarmSeverity
{
    /// <summary>提示：低优先级，仅记录不强制处理。</summary>
    Info = 0,

    /// <summary>警告：中优先级，默认级别。</summary>
    Warning = 1,

    /// <summary>严重：高优先级，通常需立即处理。</summary>
    Critical = 2,
}
