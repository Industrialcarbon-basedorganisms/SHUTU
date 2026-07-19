using System.Collections.ObjectModel;

namespace PlcHmi.Framework.UI.ViewModels;

// ============================================================================
//  诊断快照 POCO 模型 —— 宿主应用填充后交给框架层 VM 显示。
//  框架层不依赖 IPlcService / TcpServer / ClientSession 等具体类型，
//  只认这些纯数据 DTO。宿主负责把运行时对象映射到快照。
// ============================================================================

/// <summary>
/// 诊断数据快照（宿主应用定时填充，框架层定时读取显示）。
/// 所有字段都是值类型或不可变字符串，快照语义安全。
/// </summary>
public sealed class DiagnosticsSnapshot
{
    /// <summary>PLC 是否已连接。</summary>
    public bool PlcConnected { get; set; }

    /// <summary>PLC 地址描述（如 "192.168.1.100:102 DB100"）。</summary>
    public string PlcAddress { get; set; } = string.Empty;

    /// <summary>累计收到的 PLC 数据帧总数。</summary>
    public long TotalFrames { get; set; }

    /// <summary>PLC 最近连接状态变化时间（UTC）。</summary>
    public DateTime? PlcLastChangeUtc { get; set; }

    /// <summary>PLC 最近断连原因（连接成功时为空）。</summary>
    public string PlcLastReason { get; set; } = string.Empty;

    /// <summary>PLC 数据帧速率（帧/秒，由宿主计算或 VM 内部推算）。</summary>
    public double FrameRate { get; set; }

    /// <summary>当前在线客户端数。</summary>
    public int ClientCount { get; set; }

    /// <summary>注册变量总数。</summary>
    public int VariableCount { get; set; }

    /// <summary>进程启动时间（UTC），用于计算运行时长。</summary>
    public DateTime ProcessStartUtc { get; set; }

    /// <summary>当前活跃报警数。</summary>
    public int ActiveAlarmCount { get; set; }

    /// <summary>客户端会话详情列表。</summary>
    public List<ClientSessionInfo> Sessions { get; set; } = new();
}

/// <summary>
/// 单个客户端会话的诊断信息。
/// 宿主从 TcpServer.Sessions 等映射到本 DTO。
/// </summary>
public sealed class ClientSessionInfo
{
    /// <summary>会话 ID。</summary>
    public string SessionId { get; set; } = string.Empty;

    /// <summary>客户端名称（如机器名）。</summary>
    public string ClientName { get; set; } = string.Empty;

    /// <summary>连接建立时间（UTC）。</summary>
    public DateTime ConnectedUtc { get; set; }

    /// <summary>最近心跳时间（UTC）。</summary>
    public DateTime LastHeartbeatUtc { get; set; }

    /// <summary>是否已通过鉴权。</summary>
    public bool IsAuthenticated { get; set; }

    /// <summary>对端地址。</summary>
    public string RemoteEndPoint { get; set; } = string.Empty;
}
