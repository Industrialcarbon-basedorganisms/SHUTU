using System.Collections.Generic;

namespace PlcHmi.Framework.Runtime;

// ============================================================================
//  PLC 类型名 → VariableType 映射注册表。
//
//  解决问题：旧实现在通用 builder(VariableStoreBuilder.MapVarType) 里硬编码
//  "Bool"/"Byte"/"Real" 等 S7 专属类型名，换三菱/欧姆龙就失效。
//
//  设计：把「PLC 类型名 → 框架 VariableType」的映射从 builder 抽到框架层注册表。
//   - Default 预置西门子 S7 常用类型名（跨项目可直接用）；
//   - 非 S7 项目注入自己的 registry（注册本厂商类型名）；
//   - 未知类型名统一解析为 Unknown（由调用方决定跳过还是报警）。
//
//  线程安全：注册表在配置导入/构建阶段填充（单线程或初始化期），运行时只读查询。
//  内部用普通 Dictionary，未加锁——若需运行时动态注册，调用方自行串行化。
// ============================================================================

/// <summary>
/// PLC 类型名到 <see cref="VariableType"/> 的映射注册表。
/// 默认实例预置西门子 S7 常用类型；非 S7 项目可注册本厂商类型名。
/// </summary>
public sealed class VariableTypeRegistry
{
    /// <summary>
    /// 默认注册表（西门子 S7 常用类型名）。
    /// S7-1200/1500 的 String/WString/LReal/Int64 等均已预置。
    /// </summary>
    public static readonly VariableTypeRegistry Default = CreateS7Default();

    /// <summary>西门子 S7 预设（S7-1200/1500 全标量类型）。</summary>
    public static VariableTypeRegistry CreateS7Default()
    {
        // S7 约有 16 种常用标量类型，预分配容量避免扩容
        var r = new VariableTypeRegistry(capacity: 20);

        // S7 标量类型（博途 DB 块编辑器显示的类型名）
        r.RegisterBatch(
            ("Bool", VariableType.Bool),
            ("Byte", VariableType.Byte),
            ("SInt", VariableType.SByte),       // S7 有符号 8 位
            ("Int", VariableType.Int16),        // S7 有符号 16 位（即 "Int"）
            ("UInt", VariableType.UInt16),      // S7 无符号 16 位
            ("Word", VariableType.UInt16),      // 别名
            ("DInt", VariableType.Int32),       // S7 有符号 32 位
            ("UDInt", VariableType.UInt32),     // S7 无符号 32 位
            ("DWord", VariableType.UInt32),     // 别名
            ("Time", VariableType.UInt32),      // S7 Time（32 位 ms）
            ("LInt", VariableType.Int64),       // S7-1500 有符号 64 位
            ("ULInt", VariableType.UInt64),     // S7-1500 无符号 64 位
            ("Real", VariableType.Real),        // S7 Float32
            ("LReal", VariableType.LReal),      // S7-1500 Float64
            ("String", VariableType.String),    // S7 单字节串
            ("WString", VariableType.WString)   // S7 宽字符串
        );

        return r;
    }

    /// <summary>三菱（Mitsubishi，GX Works2/3）预设。
    /// 三菱数据寄存器 D 为 16 位字（默认无符号），可成对组 32 位；浮点用 REAL/浮点小数。
    /// 字节序为小端，需配合小端 codec 使用。</summary>
    public static VariableTypeRegistry CreateMitsubishiDefault()
    {
        // 三菱约有 9 种常用类型
        var r = new VariableTypeRegistry(capacity: 12);

        r.RegisterBatch(
            ("BIT", VariableType.Bool),
            ("BOOL", VariableType.Bool),
            ("WORD", VariableType.UInt16),
            ("INT", VariableType.Int16),        // 三菱 16 位有符号
            ("DWORD", VariableType.UInt32),
            ("DINT", VariableType.Int32),       // 三菱 32 位有符号
            ("REAL", VariableType.Real),        // 三菱浮点（IEEE754 单精度）
            ("LREAL", VariableType.LReal),
            ("STRING", VariableType.String)
        );

        return r;
    }

    /// <summary>欧姆龙（Omron，CX-Programmer/SYSMAC）预设。
    /// 欧姆龙 DM 区为 16 位字；按字/双字读写。字节序为小端，需配合小端 codec 使用。</summary>
    public static VariableTypeRegistry CreateOmronDefault()
    {
        // 欧姆龙约有 11 种常用类型
        var r = new VariableTypeRegistry(capacity: 15);

        r.RegisterBatch(
            ("BOOL", VariableType.Bool),
            ("BIT", VariableType.Bool),
            ("CHANNEL", VariableType.UInt16),   // 欧姆龙通道（16 位字）
            ("WORD", VariableType.UInt16),
            ("INT", VariableType.Int16),
            ("DWORD", VariableType.UInt32),
            ("LWORD", VariableType.UInt32),
            ("DINT", VariableType.Int32),
            ("REAL", VariableType.Real),
            ("LREAL", VariableType.LReal),
            ("STRING", VariableType.String)
        );

        return r;
    }

    /// <summary>Modbus 预设（Modbus TCP/RTU 通用）。
    /// Modbus 数据模型为四类表：线圈/离散输入（位）、输入寄存器/保持寄存器（16 位字）。
    /// 32 位值需成对读取两个寄存器（字节序由具体设备/实现决定）。
    /// 配合对应 codec 使用（Modbus 字/寄存器序因设备而异，通常需可配字序）。</summary>
    public static VariableTypeRegistry CreateModbusDefault()
    {
        // Modbus 约有 12 种常用类型
        var r = new VariableTypeRegistry(capacity: 15);

        r.RegisterBatch(
            // 位型（线圈 Coil / 离散输入 Discrete Input）
            ("COIL", VariableType.Bool),
            ("DISCRETE_INPUT", VariableType.Bool),
            ("BIT", VariableType.Bool),
            ("BOOL", VariableType.Bool),
            // 16 位寄存器（输入寄存器 Input Register / 保持寄存器 Holding Register）
            ("INPUT_REG", VariableType.UInt16),
            ("HOLDING_REG", VariableType.UInt16),
            ("REGISTER", VariableType.UInt16),
            ("WORD", VariableType.UInt16),
            ("INT", VariableType.Int16),
            // 32 位（双寄存器）
            ("DWORD", VariableType.UInt32),
            ("DINT", VariableType.Int32),
            ("REAL", VariableType.Real)         // 32 位浮点（双寄存器）
        );

        return r;
    }

    private readonly Dictionary<string, VariableType> _map;

    /// <summary>用指定比较器构造空注册表。默认用 OrdinalIgnoreCase（PLC 类型名大小写常不一致）。
    /// <paramref name="capacity"/> 预分配容量，避免批量注册时字典扩容。</summary>
    public VariableTypeRegistry(StringComparer? comparer = null, int capacity = 0)
        => _map = new Dictionary<string, VariableType>(capacity, comparer ?? StringComparer.OrdinalIgnoreCase);

    /// <summary>注册一个 PLC 类型名 → 框架类型的映射。已存在则覆盖。</summary>
    public void Register(string plcTypeName, VariableType type)
    {
        if (!string.IsNullOrEmpty(plcTypeName))
            _map[plcTypeName] = type;
    }

    /// <summary>
    /// 批量注册类型映射。用元组数组一次性写入，减少逐行调用的样板代码，
    /// 也便于在工厂方法中一眼看清该厂商的完整类型表。已存在的键覆盖。
    /// </summary>
    /// <example>
    /// <code>
    /// var r = new VariableTypeRegistry(capacity: 5);
    /// r.RegisterBatch(
    ///     ("FOO", VariableType.UInt16),
    ///     ("BAR", VariableType.Real)
    /// );
    /// </code>
    /// </example>
    public void RegisterBatch(params (string Name, VariableType Type)[] mappings)
    {
        foreach (var (name, type) in mappings)
        {
            Register(name, type);
        }
    }

    /// <summary>
    /// 解析 PLC 类型名为框架类型。未注册返回 <see cref="VariableType.Unknown"/>。
    /// </summary>
    public VariableType Resolve(string? plcTypeName)
        => plcTypeName is not null && _map.TryGetValue(plcTypeName, out var t) ? t : VariableType.Unknown;
}
