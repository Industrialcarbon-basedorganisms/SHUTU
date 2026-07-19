namespace PlcHmi.Framework.Runtime;

// ============================================================================
//  点位语义角色 —— 通用工业 HMI 角色分类。
//
//  设计原则：本枚举只含跨项目通用的 HMI 角色，**不含任何工艺专属语义**。
//  原因：称重/压力/温度/阀门等是具体工艺语义，不应焊死在框架层（会污染所有复用方）。
//  项目专属细分通过 LiveVariable.Tag（string?）承载——框架只认通用角色，项目层自己填 Tag。
//
//  迁移映射（旧封闭枚举 → 新通用角色 + Tag）：
//   - State        → State
//   - Weight       → Measurement, Tag="Weight"
//   - Pressure     → Measurement, Tag="Pressure"
//   - Temperature  → Measurement, Tag="Temperature"
//   - Control      → Command
//   - Valve        → Actuator
//   - Alarm        → Alarm
//   - Interlock    → Interlock
//   - Other        → Other
// ============================================================================

/// <summary>点位语义角色（工业 HMI 通用，用于按角色查询与 UI 分组）。</summary>
public enum PointSemantic
{
    /// <summary>其他/未分类。</summary>
    Other,

    /// <summary>状态（设备主状态字节/运行阶段）。</summary>
    State,

    /// <summary>测量值（温度/压力/液位/重量等过程量；细分见 Tag）。</summary>
    Measurement,

    /// <summary>设定值/目标值（SP）。</summary>
    Setpoint,

    /// <summary>命令/控制输出（下发到执行器的控制位）。</summary>
    Command,

    /// <summary>反馈/回读（执行器状态回读、阀门反馈）。</summary>
    Feedback,

    /// <summary>执行器（阀门/泵/电机等执行元件；细分见 Tag）。</summary>
    Actuator,

    /// <summary>报警字/报警位。</summary>
    Alarm,

    /// <summary>联锁（罐间互通控制、安全联锁）。</summary>
    Interlock,

    /// <summary>工艺参数（配方/批次参数）。</summary>
    Parameter,

    /// <summary>计数器/计时器值。</summary>
    Counter,
}
