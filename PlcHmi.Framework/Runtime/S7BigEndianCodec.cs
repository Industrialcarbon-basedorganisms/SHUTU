using System.Buffers.Binary;

namespace PlcHmi.Framework.Runtime;

// ============================================================================
//  西门子 S7 大端编解码器（默认实现）。
//  S7 的 DB 块数值均为大端序；String/WString 带长度头（最大长度+实际长度各 1/2 字节）。
//
//  String 布局（S7）：
//   [0] 最大长度 n  [1] 实际长度 m  [2..2+m] ASCII 字符（不足部分填充 0）
//  WString 布局（S7-1500）：
//   [0..1] 最大长度(大端)  [2..3] 实际长度(大端)  [4..4+2m] UTF-16 字符（大端）
// ============================================================================

/// <summary>
/// 西门子 S7 大端编解码器（默认实现）。
/// S7 的 DB 块 Real/Word/DWord/Time 均为大端序。
/// </summary>
public sealed class S7BigEndianCodec : IPlcValueCodec
{
    /// <summary>默认单例（无状态，可安全共享）。</summary>
    public static readonly S7BigEndianCodec Instance = new();

    public double ReadNumber(VariableType type, ReadOnlySpan<byte> bytes) => type switch
    {
        VariableType.SByte => (sbyte)bytes[0],
        VariableType.Byte => bytes[0],
        VariableType.Int16 => BinaryPrimitives.ReadInt16BigEndian(bytes),
        VariableType.UInt16 => BinaryPrimitives.ReadUInt16BigEndian(bytes),
        VariableType.Int32 => BinaryPrimitives.ReadInt32BigEndian(bytes),
        VariableType.UInt32 => BinaryPrimitives.ReadUInt32BigEndian(bytes),
        // Int64/UInt64 解码进 double：>2^53 有精度损失（HMI 场景可接受）
        VariableType.Int64 => BinaryPrimitives.ReadInt64BigEndian(bytes),
        VariableType.UInt64 => BinaryPrimitives.ReadUInt64BigEndian(bytes),
        VariableType.Real => BinaryPrimitives.ReadSingleBigEndian(bytes),
        VariableType.LReal => BinaryPrimitives.ReadDoubleBigEndian(bytes),
        _ => 0,
    };

    public void WriteNumber(VariableType type, Span<byte> bytes, double value)
    {
        switch (type)
        {
            case VariableType.SByte: bytes[0] = (byte)(sbyte)value; break;
            case VariableType.Byte:  bytes[0] = (byte)value; break;
            case VariableType.Int16:  BinaryPrimitives.WriteInt16BigEndian(bytes, (short)value); break;
            case VariableType.UInt16: BinaryPrimitives.WriteUInt16BigEndian(bytes, (ushort)value); break;
            case VariableType.Int32:  BinaryPrimitives.WriteInt32BigEndian(bytes, (int)value); break;
            case VariableType.UInt32: BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)value); break;
            case VariableType.Int64:  BinaryPrimitives.WriteInt64BigEndian(bytes, (long)value); break;
            case VariableType.UInt64: BinaryPrimitives.WriteUInt64BigEndian(bytes, (ulong)value); break;
            case VariableType.Real:   BinaryPrimitives.WriteSingleBigEndian(bytes, (float)value); break;
            case VariableType.LReal:  BinaryPrimitives.WriteDoubleBigEndian(bytes, value); break;
        }
    }

    public bool ReadBit(ReadOnlySpan<byte> singleByte, int bit) =>
        (uint)bit < 8u && singleByte.Length >= 1 && (singleByte[0] & (1 << bit)) != 0;

    /// <remarks>
    /// 并发说明：本方法读-改-写单个字节（先读再改写）。若多个调用方并发对<b>同一字节</b>
    /// 的不同位写入，需由调用方串行化（通常由 VariableStore 的写锁或外层单线程保证），
    /// 否则后写可能覆盖前写的位修改。
    /// </remarks>
    public void WriteBit(Span<byte> singleByte, int bit, bool value)
    {
        if ((uint)bit >= 8u || singleByte.Length < 1) return;
        if (value) singleByte[0] = (byte)(singleByte[0] | (1 << bit));
        else       singleByte[0] = (byte)(singleByte[0] & ~(1 << bit));
    }

    public int ReadString(VariableType type, ReadOnlySpan<byte> bytes, Span<char> dest)
    {
        if (type == VariableType.WString) return ReadWString(bytes, dest);
        return ReadAnsiString(bytes, dest);
    }

    public void WriteString(VariableType type, Span<byte> bytes, ReadOnlySpan<char> value)
    {
        if (type == VariableType.WString) { WriteWString(bytes, value); return; }
        WriteAnsiString(bytes, value);
    }

    // ----------------------------------------------------------------
    //  S7 String（单字节 ASCII）：[maxLen 1B][actualLen 1B][chars 1B each]
    // ----------------------------------------------------------------

    private static int ReadAnsiString(ReadOnlySpan<byte> bytes, Span<char> dest)
    {
        if (bytes.Length < 2) return 0;
        var actualLen = bytes[1];
        // 防御：PLC 端实际长度声明可能超过可用字节（脏数据/截断），按可用字节裁剪
        var available = Math.Min(actualLen, bytes.Length - 2);
        var n = Math.Min(available, dest.Length);
        for (var i = 0; i < n; i++)
            dest[i] = (char)bytes[2 + i];
        return n;
    }

    private static void WriteAnsiString(Span<byte> bytes, ReadOnlySpan<char> value)
    {
        if (bytes.Length < 2) return;
        // maxLen 首字节若为 0（缓冲区未初始化），按缓冲区总长度推算最大可用空间
        var maxLen = bytes[0] == 0 ? bytes.Length - 2 : bytes[0];
        var actualLen = Math.Min(value.Length, Math.Min(maxLen, bytes.Length - 2));
        // S7 String 头：[最大长度][实际长度]，不足部分应填充 0（清零尾部防残留旧数据）
        bytes[0] = (byte)Math.Min(maxLen, 254);   // S7 String 最大 254 字符
        bytes[1] = (byte)actualLen;
        for (var i = 0; i < actualLen; i++)
            bytes[2 + i] = (byte)value[i];
        // 清零尾部（actualLen 之后到 maxLen），防 PLC 端读到上次残留
        var tailStart = 2 + actualLen;
        var tailEnd = Math.Min(2 + maxLen, bytes.Length);
        for (var i = tailStart; i < tailEnd; i++)
            bytes[i] = 0;
    }

    // ----------------------------------------------------------------
    //  S7 WString（双字节 UTF-16 BE，S7-1200/1500）：
    //  [maxLen 2B BE][actualLen 2B BE][chars 2B each BE]
    // ----------------------------------------------------------------

    private static int ReadWString(ReadOnlySpan<byte> bytes, Span<char> dest)
    {
        if (bytes.Length < 4) return 0;
        var actualLen = (int)BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(2, 2));
        // 防御：声明长度可能超过可用字符数（脏数据/截断），按可用字节裁剪
        var maxChars = (bytes.Length - 4) / 2;
        var available = Math.Min(actualLen, maxChars);
        var n = Math.Min(available, dest.Length);
        for (var i = 0; i < n; i++)
            dest[i] = (char)BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(4 + i * 2, 2));
        return n;
    }

    private static void WriteWString(Span<byte> bytes, ReadOnlySpan<char> value)
    {
        if (bytes.Length < 4) return;
        // maxLen 首两字节若为 0，按缓冲区总长度推算最大可用字符数
        var maxLen = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(0, 2));
        if (maxLen == 0) maxLen = (ushort)((bytes.Length - 4) / 2);
        var maxChars = Math.Min(maxLen, (bytes.Length - 4) / 2);
        var actualLen = Math.Min(value.Length, maxChars);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.Slice(0, 2), maxLen);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.Slice(2, 2), (ushort)actualLen);
        for (var i = 0; i < actualLen; i++)
            BinaryPrimitives.WriteUInt16BigEndian(bytes.Slice(4 + i * 2, 2), (ushort)value[i]);
        // 清零尾部防残留
        var tailByteStart = 4 + actualLen * 2;
        var tailByteEnd = Math.Min(4 + (int)maxLen * 2, bytes.Length);
        for (var i = tailByteStart; i < tailByteEnd; i++)
            bytes[i] = 0;
    }

    public int SizeOf(VariableType type) => type switch
    {
        VariableType.Bool or VariableType.SByte or VariableType.Byte => 1,
        VariableType.Int16 or VariableType.UInt16 => 2,
        VariableType.Int32 or VariableType.UInt32 or VariableType.Real => 4,
        VariableType.Int64 or VariableType.UInt64 or VariableType.LReal => 8,
        // String/WString 长度由点位配置决定，框架无固定尺寸
        _ => 0,
    };
}
