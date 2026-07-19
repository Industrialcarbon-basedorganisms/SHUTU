namespace PlcHmi.Framework.Runtime;

// ============================================================================
//  PLC 值编解码策略 —— 通用框架核心抽象。
//
//  设计原则：
//   1) 基于 VariableType 分发，而非按具体类型切方法（ReadReal/ReadWord/...）。
//      这样新增 VariableType 成员只需改 codec 实现，无需改接口签名——开闭原则。
//   2) 读写对称：框架既需要解码（读 PLC 显示）也需要编码（写 PLC 控制）。
//      旧接口只有 Read，写路径无处安放，是半成品。
//   3) 全程基于 Span：零子数组分配，适合上万变量高频解码。
//
//  不同 PLC 厂商字节序不同：西门子 S7 默认大端，三菱/欧姆龙多为小端，Modbus 字序可配。
//  新增厂商支持只需实现本接口（如 S7BigEndianCodec 之于西门子）。
//
//  调用约定（字节切片由调用方负责）：
//   - ReadNumber/WriteNumber 的 bytes 长度 == SizeOf(type)；调用方须先校验边界。
//   - ReadBit/WriteBit 的 bytes 是包含目标位的单字节。
//   - ReadString/WriteString 的 bytes 是字符串区（含长度头），dest 是输出字符缓冲。
// ============================================================================

/// <summary>
/// PLC 值编解码策略：按厂商字节序在原始字节与框架值之间转换。
/// </summary>
public interface IPlcValueCodec
{
    /// <summary>
    /// 读取任意数值类型为 double。
    /// </summary>
    /// <param name="type">变量类型（须为数值型：整型/浮点；Bool/String 调用方应走 ReadBit/ReadString）。</param>
    /// <param name="bytes">字节切片，长度须 == <see cref="SizeOf"/>(type)。</param>
    /// <remarks>
    /// 整型统一解码进 double：UInt64 最大 2^64-1，double 精确到 2^53；超出有精度损失（HMI 场景可接受）。
    /// </remarks>
    double ReadNumber(VariableType type, ReadOnlySpan<byte> bytes);

    /// <summary>
    /// 把 double 值编码写入字节（写 PLC 控制）。
    /// </summary>
    /// <param name="type">目标变量类型。</param>
    /// <param name="bytes">目标字节切片，长度须 == <see cref="SizeOf"/>(type)。</param>
    /// <param name="value">要写入的值（按 type 截断/转换）。</param>
    void WriteNumber(VariableType type, Span<byte> bytes, double value);

    /// <summary>从单字节读取指定位。</summary>
    /// <param name="singleByte">包含目标位的字节（仅取 1 字节）。</param>
    /// <param name="bit">位地址 0-7。</param>
    bool ReadBit(ReadOnlySpan<byte> singleByte, int bit);

    /// <summary>向单字节写入指定位（其余位保持不变）。</summary>
    /// <param name="singleByte">目标字节（读写同一实例）。</param>
    /// <param name="bit">位地址 0-7。</param>
    /// <param name="value">位值。</param>
    void WriteBit(Span<byte> singleByte, int bit, bool value);

    /// <summary>
    /// 读取字符串到字符缓冲。按 <paramref name="type"/> 选择厂商编码格式
    /// （如 S7 String 为单字节 ASCII，S7 WString 为双字节 UTF-16 BE）。
    /// </summary>
    /// <param name="type">字符串变量类型（String 或 WString），决定头部布局与字符宽度。</param>
    /// <param name="bytes">字符串区字节（含厂商长度头，如 S7 String 的头 2 字节、WString 的头 4 字节）。</param>
    /// <param name="dest">输出字符缓冲。</param>
    /// <returns>实际读取的字符数（不会超过 dest.Length）。</returns>
    int ReadString(VariableType type, ReadOnlySpan<byte> bytes, Span<char> dest);

    /// <summary>
    /// 把字符串编码写入字节区。按 <paramref name="type"/> 选择厂商编码格式。
    /// </summary>
    /// <param name="type">字符串变量类型（String 或 WString），决定头部布局与字符宽度。</param>
    /// <param name="bytes">目标字节区（含厂商长度头）。</param>
    /// <param name="value">要写入的字符串。</param>
    void WriteString(VariableType type, Span<byte> bytes, ReadOnlySpan<char> value);

    /// <summary>
    /// 某类型占用的固定字节数。
    /// Bool=1（按字节对齐）；数值型按宽度返回；
    /// <b>String/WString 返回 0</b>（长度由点位配置决定，是动态的）。
    /// 调用方在分配字符串缓冲区时，应参考点位配置中声明的字符串区长度，
    /// 而非依赖本方法（0 不代表"无数据"）。
    /// </summary>
    int SizeOf(VariableType type);
}
