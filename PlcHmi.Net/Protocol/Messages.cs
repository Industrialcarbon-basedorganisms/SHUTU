using System.Text.Json.Serialization;

namespace PlcHmi.Net.Protocol;

/// <summary>
/// 消息类别。决定帧的解析方向与负载结构。
/// </summary>
public enum MessageKind : byte
{
    /// <summary>命令帧 Client→Server：设备控制（写位/写数值）。
    /// 服务器执行后回 ResponseMessage(RequestId=命令Id)。</summary>
    Command = 1,

    /// <summary>服务器→客户端：命令执行结果。</summary>
    Response = 2,

    /// <summary>【已废弃】原结构化快照推送 Server→Client。已被 BytesSnapshotRaw(8) 取代，
    /// 对应 DTO(SnapshotMessage/DeviceSnapshotDto) 已删除，收到本 kind 视为非法。
    /// 枚举值保留以维持 wire 数值稳定。</summary>
    Snapshot = 3,

    /// <summary>双向：心跳。</summary>
    Heartbeat = 4,

    /// <summary>服务器→客户端：点位配置同步（客户端连接时推送一次）。</summary>
    Config = 5,

    /// <summary>服务器→客户端：原始字节快照，JSON 负载（旧路径，已被 BytesSnapshotRaw 取代）。
    /// 保留枚举值以维持 wire 数值稳定；生产代码不再发送此 kind。</summary>
    BytesSnapshot = 6,

    /// <summary>客户端→服务器：鉴权握手（连接后首帧，携带共享密钥）。</summary>
    Auth = 7,

    /// <summary>服务器→客户端：原始字节快照，**二进制负载**（高频推送用，省 JSON/Base64 开销）。
    /// 负载格式见 FrameProtocol.EncodeBinarySnapshot：[DbNumber 4B][Ticks 8B][Len 4B][RawBytes]。</summary>
    BytesSnapshotRaw = 8,

    /// <summary>服务器→客户端：PLC 连接状态变化通知。PLC 连接/断开时推送。</summary>
    PlcStatus = 9,

    /// <summary>服务器→客户端：工艺流程图布局推送。服务器编辑保存后自动推送给所有客户端。</summary>
    LayoutPush = 10,
}

/// <summary>
/// 消息基类。所有帧统一携带版本与时间戳，便于排查。
/// </summary>
public abstract class Message
{
    /// <summary>消息类别。</summary>
    public abstract MessageKind Kind { get; }

    /// <summary>
    /// 消息 ID（用于命令-响应匹配，如鉴权握手）。
    /// 默认空串：单向消息（心跳/快照/配置推送）不需要 Id，避免高频消息的 Guid 分配开销。
    /// 需要请求-响应匹配的消息（如 <see cref="AuthMessage"/>）在构造时显式生成 Id。
    /// </summary>
    public string Id { get; set; } = "";

    /// <summary>时间戳（UTC ISO 8601）。</summary>
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>响应：Server→Client。</summary>
public sealed class ResponseMessage : Message
{
    public override MessageKind Kind => MessageKind.Response;

    /// <summary>对应的命令 ID。</summary>
    public string RequestId { get; set; } = "";

    public bool Success { get; set; }
    public string? Error { get; set; }

    /// <summary>
    /// 查询命令的结果数据（JSON 字符串）。
    /// 约定：内层为查询结果的 JSON 序列化字符串（如配方列表、设备状态），
    /// 由调用方反序列化。用 string? 而非 JsonElement 是为了让协议层不依赖具体返回类型，
    /// 保持序列化契约稳定（新增查询类型不改协议帧结构）。
    /// </summary>
    public string? Data { get; set; }
}

/// <summary>心跳：双向。</summary>
public sealed class HeartbeatMessage : Message
{
    public override MessageKind Kind => MessageKind.Heartbeat;
    /// <summary>发送方单调时钟（TickCount64），仅诊断用。连接存活判定不依赖本字段，
    /// 服务端用收到心跳的时刻（UTC）更新探活时间戳，避免跨机时钟不一致导致的误判。</summary>
    public long Tick { get; set; } = Environment.TickCount64;
}

/// <summary>
/// 鉴权握手：Client→Server，连接后首帧携带共享密钥。
/// 服务器校验通过回 ResponseMessage(Success=true)，否则回 Success=false 并踢除。
/// 鉴权关闭时服务器不校验，客户端发不发握手均可（向后兼容）。
/// </summary>
public sealed class AuthMessage : Message
{
    public override MessageKind Kind => MessageKind.Auth;
    /// <summary>共享密钥（明文传输，仅内网/可信网络使用；生产建议配合网络层加密）。</summary>
    public string? Secret { get; set; }
    /// <summary>客户端标识（可选，日志用）。</summary>
    public string? ClientId { get; set; }

    /// <summary>鉴权握手需要 Id 做请求-响应匹配（客户端存 Id，服务端回 ResponseMessage.RequestId），
    /// 故构造时显式生成。其余单向消息（心跳/快照/配置）不生成 Id 以省分配开销。</summary>
    public AuthMessage() => Id = Guid.NewGuid().ToString("N");
}

/// <summary>
/// 点位配置同步：服务器→客户端，客户端连接时推送一次。
/// 客户端据此用 VariableStoreBuilder 构建本地同名变量表，之后用 BytesSnapshot 同步值。
/// ConfigJson 为 PlantPointConfig 序列化（不在本协议层定义，避免反向依赖）。
/// </summary>
public sealed class ConfigMessage : Message
{
    public override MessageKind Kind => MessageKind.Config;
    public string ConfigJson { get; set; } = "{}";
}

/// <summary>
/// 原始字节快照：服务器→客户端，周期推送 DB 块字节。
/// 客户端收到后用本地 VariableStore.UpdateAll(字节) 同步全部变量值。
/// 任何配置下的变量都能同步（仅传原始字节，客户端按本地变量表解码）。
/// </summary>
/// <remarks>
/// 高频消息（500ms 广播），走**二进制负载**（BytesSnapshotRaw）以省 JSON/Base64 开销：
/// 960B 原始字节经 JSON+Base64 膨胀到 ~1.5KB，二进制仅 ~976B。
/// 编解码见 FrameProtocol.EncodeBinarySnapshot / DecodeBinarySnapshot。
/// </remarks>
public sealed class BytesSnapshotMessage : Message
{
    /// <summary>固定返回 BytesSnapshotRaw，使 FrameProtocol 自动选择二进制编码路径。</summary>
    public override MessageKind Kind => MessageKind.BytesSnapshotRaw;
    public byte[] RawBytes { get; set; } = Array.Empty<byte>();
    public int DbNumber { get; set; }
    public DateTime SourceTimestampUtc { get; set; }
}

/// <summary>
/// 写入类型。决定服务器端调用 IPlcService 的哪个写入方法。
/// </summary>
public enum WriteType
{
    /// <summary>按位写（阀门/控制位，Bool 类型变量）。</summary>
    Bit = 0,

    /// <summary>按数值写（设定值/参数，Real/Word/DWord 等数值类型变量）。</summary>
    Number = 1,
}

/// <summary>
/// 命令帧：Client→Server，请求写入 PLC 某个点位。
/// 服务器收到后查 VariableStore 解析地址，调 IPlcService.Write* 执行写入，
/// 然后回 ResponseMessage(RequestId = 本命令 Id) 告知结果。
/// </summary>
public sealed class CommandMessage : Message
{
    public override MessageKind Kind => MessageKind.Command;

    /// <summary>目标设备键（与 VariableStore 的 DeviceKey 一致，如 "TankA"）。</summary>
    public string DeviceKey { get; set; } = "";

    /// <summary>目标点位名（与 LiveVariable.Name 一致，如 "接料" "6#阀"）。</summary>
    public string PointName { get; set; } = "";

    /// <summary>写入类型：Bit 按位写，Number 按数值写。</summary>
    public WriteType WriteType { get; set; }

    /// <summary>写入的数值（WriteType=Number 时有效）。</summary>
    public double NumberValue { get; set; }

    /// <summary>写入的布尔值（WriteType=Bit 时有效）。</summary>
    public bool BitValue { get; set; }

    /// <summary>命令需要 Id 做请求-响应匹配，故构造时显式生成。</summary>
    public CommandMessage() => Id = Guid.NewGuid().ToString("N");
}

/// <summary>
/// PLC 连接状态通知：服务器→客户端。
/// PLC 连接或断开时，服务器向所有在线客户端广播本消息。
/// 客户端据此在状态栏显示 PLC 连接指示灯。
/// </summary>
public sealed class PlcStatusMessage : Message
{
    public override MessageKind Kind => MessageKind.PlcStatus;

    /// <summary>PLC 是否已连接。</summary>
    public bool IsConnected { get; set; }

    /// <summary>断开原因（仅 IsConnected=false 时有意义）。</summary>
    public string? Reason { get; set; }
}

/// <summary>
/// 工艺流程图布局推送：服务器→客户端。
/// 服务器在编辑模式下保存布局后，自动把布局 JSON 广播给所有在线客户端。
/// 客户端收到后覆盖本地布局文件并刷新视图。
/// </summary>
public sealed class LayoutPushMessage : Message
{
    public override MessageKind Kind => MessageKind.LayoutPush;

    /// <summary>完整布局 JSON（process-layout.json 的内容）。</summary>
    public string LayoutJson { get; set; } = "{}";
}
