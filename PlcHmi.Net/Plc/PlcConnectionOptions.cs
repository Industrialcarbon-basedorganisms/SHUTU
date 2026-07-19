using S7.Net;

namespace PlcHmi.Net.Plc;

/// <summary>
/// PLC 连接配置。西门子 S7 以太网：IP/Rack/Slot/CPU 型号 + 数据块布局。
/// </summary>
/// <remarks>
/// 框架层配置：默认值为通用工程常量（不引用任何业务层常量）。
/// 应用层（如 ServerAppOptions.ToPlcConnectionOptions）可按现场工艺覆盖。
/// </remarks>
public sealed class PlcConnectionOptions
{
    /// <summary>PLC IP 地址。</summary>
    public string IpAddress { get; set; } = "192.168.1.10";

    /// <summary>PLC 端口（S7 协议默认 102）。</summary>
    public int Port { get; set; } = 102;

    /// <summary>CPU 型号。S7-1200/1500 选 S71500。</summary>
    public CpuType CpuType { get; set; } = CpuType.S71500;

    public short Rack { get; set; } = 0;
    public short Slot { get; set; } = 1;

    /// <summary>HMI 交互数据块号（普通上位机读写）。默认 DB1。</summary>
    public int HmiDbNumber { get; set; } = 1;

    /// <summary>HMI 数据块总字节长度。默认 960（12 设备 × 80 字节的典型布局），
    /// 应用层应按实际 DB 块长度覆盖。</summary>
    public int HmiDbByteCount { get; set; } = 960;

    /// <summary>轮询周期，毫秒。默认 100ms（典型 HMI 刷新周期）。</summary>
    public int PollIntervalMs { get; set; } = 100;

    /// <summary>读超时，毫秒。</summary>
    public int ReadTimeoutMs { get; set; } = 3000;

    /// <summary>写超时，毫秒。</summary>
    public int WriteTimeoutMs { get; set; } = 3000;

    /// <summary>重连基础间隔，毫秒（指数退避上限 30s）。</summary>
    public int ReconnectBaseMs { get; set; } = 1000;
    public int ReconnectMaxMs { get; set; } = 30000;

    /// <summary>启动时是否自动连接（无真实 PLC 时可关闭，便于联调）。</summary>
    public bool AutoConnect { get; set; } = true;
}
