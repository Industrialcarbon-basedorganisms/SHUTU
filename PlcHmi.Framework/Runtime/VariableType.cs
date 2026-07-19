namespace PlcHmi.Framework.Runtime;

// ============================================================================
//  变量类型（通用框架核心）—— 覆盖主流 PLC 厂商（S7/三菱/欧姆龙/Modbus）的标量类型。
//  设计原则：类型集必须是封闭的、可枚举的，但足以表达任何厂商的标量点位。
//  每种类型的字节宽度与编解码方式由 IPlcValueCodec 按本枚举分发处理。
//
//  数值统一解码进 double（LiveVariable.NumericValue）：
//   - 整型：UInt64 最大 2^64-1，double 可精确表达到 2^53；超出会有精度损失。
//     对 HMI 显示场景可接受（阀门位图/计数值很少超 2^53）。
//     若需 Int64 精确值，留作后续扩展点（如新增 Int64Value 属性）。
// ============================================================================

/// <summary>变量读取类型（通用框架用，与具体 PLC 解耦）。</summary>
public enum VariableType
{
    /// <summary>未知/不支持（解析失败或 Struct/UDT 行）。</summary>
    Unknown,

    /// <summary>布尔（1 位）。</summary>
    Bool,

    // ---- 8 位 ----
    /// <summary>有符号 8 位整数。</summary>
    SByte,
    /// <summary>无符号 8 位整数。</summary>
    Byte,

    // ---- 16 位 ----
    /// <summary>有符号 16 位整数。</summary>
    Int16,
    /// <summary>无符号 16 位整数（对应 S7 Word）。</summary>
    UInt16,

    // ---- 32 位 ----
    /// <summary>有符号 32 位整数。</summary>
    Int32,
    /// <summary>无符号 32 位整数（对应 S7 DWord/Time）。</summary>
    UInt32,

    // ---- 64 位 ----
    /// <summary>有符号 64 位整数（注意：解码进 double，&gt;2^53 有精度损失）。</summary>
    Int64,
    /// <summary>无符号 64 位整数（注意：解码进 double，&gt;2^53 有精度损失）。</summary>
    UInt64,

    // ---- 浮点 ----
    /// <summary>32 位浮点（S7 Real / IEEE 754 single）。</summary>
    Real,
    /// <summary>64 位浮点（S7-1500 LReal / IEEE 754 double）。</summary>
    LReal,

    // ---- 字符串 ----
    /// <summary>单字节字符串（S7 String，每字符 1 字节）。</summary>
    String,
    /// <summary>宽字符串（S7 WString，每字符 2 字节）。</summary>
    WString,
}
