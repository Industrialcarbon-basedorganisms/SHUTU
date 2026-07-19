namespace TiaOpennessWpf.Services;

/// <summary>
/// 通知级别（与 AuditService.AuditSeverity 分离，避免语义耦合）。
/// 驱动 Toast 卡片配色 + 图标 + 自动消失时长。
/// </summary>
public enum NotifySeverity
{
    /// <summary>信息（蓝色，4s 消失）。</summary>
    Info,
    /// <summary>成功（绿色，3.5s 消失）。</summary>
    Success,
    /// <summary>警告（橙色，5s 消失）。</summary>
    Warning,
    /// <summary>错误（红色，7s 消失）。</summary>
    Error,
}

/// <summary>
/// 统一通知服务抽象：所有 ViewModel 通过它向用户反馈操作结果。
/// 实现把消息分发到 Toast 浮层（右上角浮层卡片）。
/// </summary>
public interface INotificationService
{
    /// <summary>信息提示（蓝色 Toast，4s 自动消失）。</summary>
    void Info(string message, string? title = null);

    /// <summary>成功提示（绿色 Toast，3.5s 自动消失）。</summary>
    void Success(string message, string? title = null);

    /// <summary>警告提示（橙色 Toast，5s 自动消失）。</summary>
    void Warning(string message, string? title = null);

    /// <summary>错误提示（红色 Toast，7s 自动消失；建议配合 FluentMessageBox 用于需用户确认的错误）。</summary>
    void Error(string message, string? title = null);
}
