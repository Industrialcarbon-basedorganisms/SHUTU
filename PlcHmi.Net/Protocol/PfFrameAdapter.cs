using TouchSocket.Core;

namespace PlcHmi.Net.Protocol;

/// <summary>
/// 后发酵协议的固定头适配器：仅负责**接收侧**分帧（粘包/半包）。
/// 帧格式见 <see cref="FrameProtocol"/>：[Kind 1B][BodyLength 4B 大端][Body]。
/// </summary>
/// <remarks>
/// 发送侧不依赖本适配器的对象→字节转换：发送方直接调 <c>FrameProtocol.Encode(message)</c>
/// 得到 byte[]，再用 socket 的 <c>SendAsync(byte[])</c> 裸字节发送（绕过适配器，最简单可靠）。
/// 故本类只覆盖接收侧，无需重写发送侧的 IRequestInfoBuilder 逻辑。
/// </remarks>
public sealed class PfFrameAdapter : CustomFixedHeaderDataHandlingAdapter<PfRequestInfo>
{
    /// <summary>固定头长度：1B Kind + 4B BodyLength。</summary>
    public override int HeaderLength => FrameProtocol.HeaderLength;

    /// <summary>创建一个新的请求信息实例（TouchSocket 每帧调一次，填充后交给接收回调）。</summary>
    protected override PfRequestInfo GetInstance() => new();
}
