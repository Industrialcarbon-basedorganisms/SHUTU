using PlcHmi.Framework.Runtime;

namespace PlcHmi.Net.Plc;

/// <summary>
/// PLC 通信服务抽象。服务器独占一个实现（唯一双通道连接）。
/// 抽象出来便于单元测试注入模拟 PLC，以及将来换协议。
/// </summary>
public interface IPlcService : IAsyncDisposable
{
    /// <summary>当前是否已连接。</summary>
    bool IsConnected { get; }

    /// <summary>连接状态变化事件。</summary>
    event EventHandler<PlcConnectionEventArgs>? ConnectionChanged;

    /// <summary>
    /// 每次轮询读到完整 DB 块原始字节时触发（数据到达事件）。
    /// 注意：本事件在**后台轮询线程**触发，订阅者若需更新 UI 须自行 Marshal 到 UI 线程。
    /// </summary>
    event EventHandler<PlcDataReceivedEventArgs>? DataReceived;

    /// <summary>连接 PLC 并启动轮询。</summary>
    Task ConnectAsync(CancellationToken ct = default);

    /// <summary>断开连接并停止轮询。</summary>
    Task DisconnectAsync();

    /// <summary>读取 HMI DB 块的原始字节（一次性）。</summary>
    Task<byte[]> ReadBytesAsync(int dbNumber, int startByte, int count, CancellationToken ct = default);

    /// <summary>
    /// 写入数值（强类型，按 <see cref="VariableType"/> 分发编码）。
    /// 内部用 IPlcValueCodec 按 PLC 字节序编码为字节后写入 DB 块。
    /// </summary>
    /// <param name="dbNumber">DB 块号。</param>
    /// <param name="byteOffset">起始字节偏移。</param>
    /// <param name="type">写入类型（决定编码字节数与字节序）。</param>
    /// <param name="value">要写入的值（按 type 截断/转换）。</param>
    Task WriteNumberAsync(int dbNumber, int byteOffset, VariableType type, double value, CancellationToken ct = default);

    /// <summary>
    /// 写入字符串（按 codec 编码，含厂商长度头）。
    /// </summary>
    /// <param name="dbNumber">DB 块号。</param>
    /// <param name="byteOffset">字符串区起始字节偏移。</param>
    /// <param name="type">字符串类型（String 或 WString），决定编码格式与头部布局。</param>
    /// <param name="value">要写入的字符串。</param>
    Task WriteStringAsync(int dbNumber, int byteOffset, VariableType type, ReadOnlyMemory<char> value, CancellationToken ct = default);

    /// <summary>按位写（阀门/控制位）。</summary>
    Task WriteBitAsync(int dbNumber, int startByte, int bit, bool value, CancellationToken ct = default);

    /// <summary>
    /// 批量按位写（同时操作多个阀门/控制位）。高性能场景（如批量开阀）用本方法，
    /// 避免多次 WriteBitAsync 的多次网络往返（RTT）。
    /// </summary>
    /// <param name="dbNumber">DB 块号。</param>
    /// <param name="writes">要写入的位列表（字节偏移+位+值）。实现应尽量合并为单次 PLC 写。</param>
    Task WriteBitsAsync(int dbNumber, IReadOnlyList<(int byteOffset, int bit, bool value)> writes, CancellationToken ct = default);
}

public sealed class PlcConnectionEventArgs : EventArgs
{
    public bool IsConnected { get; init; }
    public string? Reason { get; init; }
    public DateTime TimestampUtc { get; } = DateTime.UtcNow;
}

public sealed class PlcDataReceivedEventArgs : EventArgs
{
    /// <summary>
    /// HMI DB 块原始字节。
    /// ⚠ 实现契约：每次事件必须提供**独立的字节数组副本**，不得复用/返回同一缓冲区。
    /// 订阅者可能在后台线程异步处理（如历史写入），若实现复用缓冲区，下一次轮询会覆盖旧数据，
    /// 导致订阅者读到被篡改的半新半旧帧。S7PlcService 已遵守本契约。
    /// </summary>
    public required byte[] RawBytes { get; init; }

    public int DbNumber { get; init; }
    public DateTime TimestampUtc { get; } = DateTime.UtcNow;
}
