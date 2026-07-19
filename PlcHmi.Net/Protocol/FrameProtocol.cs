using System.Buffers.Binary;
using System.Text.Json;

namespace PlcHmi.Net.Protocol;

/// <summary>
/// TCP 帧编解码。定长 5 字节头 + 负载（TouchSocket 固定头风格）：
///   [Kind 1B][BodyLength 4B,大端][Body N B]
/// 分帧（粘包/半包）由 TouchSocket 的固定头适配器负责；本类只负责「帧头读写」与「负载编解码」。
/// </summary>
/// <remarks>
/// 负载按 Kind 分两路径：
///  - BytesSnapshotMessage 走二进制负载（高频，省 JSON/Base64 开销）
///  - 其余走 UTF-8 JSON 负载（低频，可读性优先）
/// 多态不靠 $type，靠帧头第 0 字节的 Kind（wire 契约核心）。
/// </remarks>
public static class FrameProtocol
{
    /// <summary>帧头长度：1B Kind + 4B BodyLength。</summary>
    public const int HeaderLength = 5;

    /// <summary>负载最大长度（4MB），防御异常大帧。</summary>
    public const int MaxPayloadLength = 4 * 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        // 枚举用字符串名（可读），多态用 Kind 字段而非 $type。
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>把消息序列化为完整帧（头+负载）。</summary>
    public static byte[] Encode(Message message)
    {
        // 高频的 BytesSnapshotMessage 走二进制负载（省 JSON/Base64 开销）；
        // 其余消息走 JSON 负载（低频，可读性优先）。
        byte[] payload;
        if (message is BytesSnapshotMessage snap)
            payload = EncodeBinarySnapshot(snap);
        else
            payload = JsonSerializer.SerializeToUtf8Bytes(message, message.GetType(), JsonOptions);

        if (payload.Length > MaxPayloadLength)
            throw new InvalidOperationException($"负载超限：{payload.Length} > {MaxPayloadLength}");

        var frame = new byte[HeaderLength + payload.Length];
        frame[0] = (byte)message.Kind;
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(1, 4), payload.Length);
        payload.CopyTo(frame, HeaderLength);
        return frame;
    }

    /// <summary>从负载字节还原为具体消息类型。</summary>
    public static Message DecodePayload(MessageKind kind, byte[] payload)
    {
        // 二进制快照（高频）单独走二进制解码
        if (kind == MessageKind.BytesSnapshotRaw)
            return DecodeBinarySnapshot(payload);

        return kind switch
        {
            MessageKind.Command => Deserialize<CommandMessage>(payload),
            MessageKind.Response => Deserialize<ResponseMessage>(payload),
            MessageKind.Heartbeat => Deserialize<HeartbeatMessage>(payload),
            MessageKind.Config => Deserialize<ConfigMessage>(payload),
            MessageKind.BytesSnapshot => Deserialize<BytesSnapshotMessage>(payload),
            MessageKind.Auth => Deserialize<AuthMessage>(payload),
            MessageKind.PlcStatus => Deserialize<PlcStatusMessage>(payload),
            MessageKind.LayoutPush => Deserialize<LayoutPushMessage>(payload),
            _ => throw new InvalidDataException($"未知或已废弃的消息类别: {kind}"),
        };

        static Message Deserialize<T>(byte[] p) where T : Message
            => JsonSerializer.Deserialize<T>(p, JsonOptions)
               ?? throw new InvalidDataException("反序列化得到 null");
    }

    // ============================================================================
    //  BytesSnapshot 二进制负载编解码（高频路径，省 JSON/Base64 开销）
    //
    //  负载格式（16 + N 字节，全大端）：
    //    [0..3]   DbNumber        (UInt32)
    //    [4..11]  SourceTimestampUtc (Int64, DateTime.Ticks)
    //    [12..15] RawBytesLength  (Int32)
    //    [16..]   RawBytes        (原始 DB 块字节)
    //
    //  对比 JSON+Base64：960B 原始字节经 JSON 包装约 ~1.5KB；二进制仅 16+960=976B。
    //  500ms 广播 × N 客户端下显著省 CPU（无序列化反射）与带宽。
    // ============================================================================

    /// <summary>二进制快照负载头部长度（DbNumber+Ticks+Len）。</summary>
    private const int BinarySnapshotHeaderLength = 16;

    /// <summary>把 BytesSnapshotMessage 编码为二进制负载字节。</summary>
    private static byte[] EncodeBinarySnapshot(BytesSnapshotMessage msg)
    {
        var raw = msg.RawBytes ?? Array.Empty<byte>();
        var payload = new byte[BinarySnapshotHeaderLength + raw.Length];
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(0, 4), (uint)msg.DbNumber);
        BinaryPrimitives.WriteInt64BigEndian(payload.AsSpan(4, 8), msg.SourceTimestampUtc.Ticks);
        BinaryPrimitives.WriteInt32BigEndian(payload.AsSpan(12, 4), raw.Length);
        Buffer.BlockCopy(raw, 0, payload, BinarySnapshotHeaderLength, raw.Length);
        return payload;
    }

    /// <summary>从二进制负载还原 BytesSnapshotMessage。格式非法抛 InvalidDataException。</summary>
    public static Message DecodeBinarySnapshot(byte[] payload)
    {
        if (payload.Length < BinarySnapshotHeaderLength)
            throw new InvalidDataException($"二进制快照负载过短：{payload.Length} < {BinarySnapshotHeaderLength}");

        var dbNumber = (int)BinaryPrimitives.ReadUInt32BigEndian(payload.AsSpan(0, 4));
        var ticks = BinaryPrimitives.ReadInt64BigEndian(payload.AsSpan(4, 8));
        var rawLen = BinaryPrimitives.ReadInt32BigEndian(payload.AsSpan(12, 4));

        // 长度校验：防声明长度超出实际负载（脏数据/截断）
        if (rawLen < 0 || rawLen > MaxPayloadLength - BinarySnapshotHeaderLength
            || rawLen > payload.Length - BinarySnapshotHeaderLength)
            throw new InvalidDataException($"二进制快照 RawBytesLength 非法：{rawLen}（负载 {payload.Length}）");

        var raw = new byte[rawLen];
        Buffer.BlockCopy(payload, BinarySnapshotHeaderLength, raw, 0, rawLen);
        return new BytesSnapshotMessage
        {
            DbNumber = dbNumber,
            SourceTimestampUtc = new DateTime(ticks, DateTimeKind.Utc),
            RawBytes = raw,
        };
    }
}
