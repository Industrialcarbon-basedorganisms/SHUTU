namespace PlcHmi.Framework.Runtime;

// ============================================================================
//  数值变化去抖阈值（可配置）。
//  PLC 模拟量（如 S7 Real，约 7 位有效数字）末位会反复跳动，若用精确比较会触发大量
//  无意义 PropertyChanged，放大为 UI 刷新风暴。本阈值组合判定"是否真的变了"：
//    |Δ| > |新值| × RelativeEpsilon + AbsoluteEpsilon
//
//  - RelativeEpsilon：吸收与量级成正比的末位抖动；
//  - AbsoluteEpsilon：新值接近 0 时退化为绝对地板，避免漏报小信号。
//  整型（Byte/Word/DWord 等）相等比较天然精确，阈值不影响它们。
//
//  可注入：LiveVariable 构造接受 NumericDebounceOptions?（null 用 Default）。
//  不做"每变量不同阈值"——全局一致已满足工业 HMI 需求，逐变量配置是过度设计。
// ============================================================================

/// <summary>
/// 数值变化去抖阈值。判定 PLC 模拟量是否"真正变化"以抑制末位抖动通知。
/// </summary>
public sealed class NumericDebounceOptions
{
    /// <summary>
    /// 默认阈值：吸收 S7 Real 末位抖动（量级无关）。
    /// 1e-5 对应约 5 位有效数字的判定精度，与 S7 Real 的 7 位有效数字留出余量。
    /// </summary>
    public const double DefaultRelativeEpsilon = 1e-5;

    /// <summary>
    /// 默认绝对地板：新值接近 0 时退化为绝对阈值，避免漏报小信号。
    /// 1e-6 足以区分"真实 0"与"极小噪声"。
    /// </summary>
    public const double DefaultAbsoluteEpsilon = 1e-6;

    /// <summary>默认单例（无状态，可安全共享）。</summary>
    public static readonly NumericDebounceOptions Default = new();

    private double _relativeEpsilon = DefaultRelativeEpsilon;
    private double _absoluteEpsilon = DefaultAbsoluteEpsilon;

    /// <summary>相对量级阈值（与新值成正比，吸收末位抖动）。必须 ≥0，负值会抛异常。</summary>
    public double RelativeEpsilon
    {
        get => _relativeEpsilon;
        init => _relativeEpsilon = value >= 0 ? value
            : throw new ArgumentOutOfRangeException(nameof(value), value, "RelativeEpsilon 必须 ≥ 0");
    }

    /// <summary>绝对地板阈值（新值接近 0 时生效，避免漏报小信号）。必须 ≥0，负值会抛异常。</summary>
    public double AbsoluteEpsilon
    {
        get => _absoluteEpsilon;
        init => _absoluteEpsilon = value >= 0 ? value
            : throw new ArgumentOutOfRangeException(nameof(value), value, "AbsoluteEpsilon 必须 ≥ 0");
    }
}
