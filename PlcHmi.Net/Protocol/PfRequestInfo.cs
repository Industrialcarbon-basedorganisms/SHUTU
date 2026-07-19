using System.Buffers.Binary;
using TouchSocket.Core;

namespace PlcHmi.Net.Protocol;

/// <summary>
/// 固定头请求信息：承载一帧解码后的 <see cref="Message"/>。
/// TouchSocket 接收侧分帧流程：
///   1) 适配器读满 <see cref="FrameProtocol.HeaderLength"/> 字节头 → 调 <see cref="OnParsingHeader"/>
///      解析 Kind + BodyLength，返回是否合法。
///   2) 适配器按 <see cref="BodyLength"/> 读满 body → 调 <see cref="OnParsingBody"/>
///      用 <see cref="FrameProtocol.DecodePayload"/> 还原 Message，存入 <see cref="Body"/>。
///   3) 适配器把本对象经 <see cref="ReceivedDataEventArgs.RequestInfo"/> 交给接收回调。
/// </summary>
public sealed class PfRequestInfo : IFixedHeaderRequestInfo
{
    /// <summary>帧头解析出的消息类别（供 <see cref="OnParsingBody"/> 决定 JSON/二进制解码路径）。</summary>
    public MessageKind Kind { get; private set; }

    /// <summary>解码后的消息对象。仅在 <see cref="OnParsingBody"/> 成功后有效。</summary>
    public Message? Body { get; private set; }

    // ---- IFixedHeaderRequestInfo ----

    /// <summary>body 字节数（头里读出）。适配器据此决定还需读多少 body 字节。</summary>
    public int BodyLength { get; private set; }

    /// <summary>
    /// 解析 5 字节头：[Kind 1B][BodyLength 4B 大端]。
    /// </summary>
    /// <returns>true=合法头；false=非法（适配器会前推 1 字节重试，实现脏数据同步）。</returns>
    public bool OnParsingHeader(ReadOnlySpan<byte> header)
    {
        if (header.Length < FrameProtocol.HeaderLength) return false;
        Kind = (MessageKind)header[0];
        BodyLength = BinaryPrimitives.ReadInt32BigEndian(header.Slice(1, 4));
        // 长度防御：负值/超限视为非法头，触发适配器前推重试
        return BodyLength >= 0 && BodyLength <= FrameProtocol.MaxPayloadLength;
    }

    /// <summary>
    /// 解析 body：按 Kind 调 <see cref="FrameProtocol.DecodePayload"/> 还原 Message。
    /// 单帧解码失败不影响后续：返回 false 让适配器丢弃本帧（body 已收齐，不会破坏后续帧边界）。
    /// </summary>
    public bool OnParsingBody(ReadOnlySpan<byte> body)
    {
        try
        {
            // Span→byte[] 拷贝一份（解码侧需要独立 byte[]，不持有适配器内部缓冲）
            var bytes = body.ToArray();
            Body = FrameProtocol.DecodePayload(Kind, bytes);
            return true;
        }
        catch
        {
            // 单帧解析失败：丢弃本帧，Body 保持 null，调用方应判空
            return false;
        }
    }
}
