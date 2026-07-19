using Serilog;

namespace PlcHmi.Framework.Authentication;

// ============================================================================
//  客户端鉴权 —— 共享密钥握手（通用框架能力）。
//  设计目标：
//   1) 默认关闭（enabled=false），与现有无鉴权客户端完全兼容；
//   2) 开启后调用方必须在握手时限内校验匹配密钥，否则踢除；
//   3) 密钥为空时视为未配置——放行但告警（避免配错导致全断）。
//
//  框架解耦要点：本类不依赖任何项目专属协议帧或配置类型。
//   - 不引用 AuthMessage（协议层）：调用方负责把协议帧解包为原语 (secret, clientId) 传入；
//   - 不引用 AuthOptions（配置层）：调用方负责从配置绑定原语 (enabled, sharedSecret) 传入。
//  这样框架可被任意协议/配置体系的上位机复用。
//
//  注意：密钥由调用方以明文传入，仅适用于内网/可信网络；跨不可信网络应叠加 TLS/VPN。
// ============================================================================

/// <summary>鉴权结果。</summary>
public enum AuthResult
{
    /// <summary>通过。</summary>
    Authorized,
    /// <summary>密钥不匹配。</summary>
    Rejected,
    /// <summary>鉴权关闭，无需校验（直接放行）。</summary>
    Disabled,
}

/// <summary>
/// 鉴权器抽象。调用方（如 TCP 服务器）在客户端首帧前调用判定是否放行。
/// 实现应是线程安全的（多会话并发校验）。
/// </summary>
public interface IAuthenticator
{
    /// <summary>是否启用鉴权。</summary>
    bool IsEnabled { get; }

    /// <summary>判定握手密钥是否通过。</summary>
    /// <param name="secret">客户端提交的共享密钥。</param>
    /// <param name="clientId">客户端标识（可选，仅日志用）。</param>
    AuthResult Authorize(string? secret, string? clientId);
}

/// <summary>共享密钥鉴权实现。</summary>
public sealed class SharedSecretAuthenticator : IAuthenticator
{
    private readonly bool _enabled;
    private readonly string _sharedSecret;
    private readonly ILogger _logger;

    /// <param name="enabled">是否启用鉴权。</param>
    /// <param name="sharedSecret">共享密钥（enabled=true 时必填）。</param>
    /// <param name="logger">日志器。</param>
    public SharedSecretAuthenticator(bool enabled, string sharedSecret, ILogger logger)
    {
        _enabled = enabled;
        _sharedSecret = sharedSecret ?? "";
        _logger = logger.ForContext<SharedSecretAuthenticator>();
        // 启动即严格校验：启用鉴权但密钥为空属于配置错误，应在启动阶段暴露
        // 而非运行时"伪安全"放行（避免运维忽略 Warning 日志导致无密钥运行）。
        if (enabled && string.IsNullOrEmpty(_sharedSecret))
            throw new InvalidOperationException(
                "鉴权已启用(enabled=true)但 SharedSecret 为空——请配置共享密钥，或关闭鉴权(enabled=false)。");
    }

    public bool IsEnabled => _enabled;

    public AuthResult Authorize(string? secret, string? clientId)
    {
        if (!_enabled) return AuthResult.Disabled;

        // 密钥未配置：放行但告警（避免配错锁死所有客户端）
        if (string.IsNullOrEmpty(_sharedSecret))
        {
            _logger.Warning("鉴权已启用但 SharedSecret 为空，放行所有客户端（请检查配置）");
            return AuthResult.Authorized;
        }

        // 常量时间比较，防计时侧信道（虽内网场景威胁低，但成本低）
        if (CryptographicEquals(secret, _sharedSecret))
        {
            _logger.Information("客户端鉴权通过 {Client}", clientId ?? "?");
            return AuthResult.Authorized;
        }

        _logger.Warning("客户端鉴权失败 {Client}", clientId ?? "?");
        return AuthResult.Rejected;
    }

    /// <summary>
    /// 常量时间字符串比较：总是遍历服务器密钥 b 的固定长度，避免基于长度的提前返回
    /// 泄露密钥长度信息。客户端 a 比较短/超长时，对应位置按 0 异或（必然产生差异→不相等），
    /// 但不提前返回，保证计时只取决于 b.Length（服务器侧固定值）。
    /// </summary>
    private static bool CryptographicEquals(string? a, string b)
    {
        var diff = 0;
        for (var i = 0; i < b.Length; i++)
        {
            // a 为空或越界位置取 0，与 b 异或产生差异；不提前返回
            var ac = (a is not null && i < a.Length) ? a[i] : (char)0;
            diff |= ac ^ b[i];
        }
        // 长度不同必然不等（差异已累加），但仍遍历完 b，不泄露长度
        return diff == 0 && a is not null && a.Length == b.Length;
    }
}
