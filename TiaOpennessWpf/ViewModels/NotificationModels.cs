using System.Windows.Input;
using TiaOpennessWpf.Services;

namespace TiaOpennessWpf.ViewModels;

/// <summary>
/// 一条 Toast 通知项（右上角浮层卡片）。
/// 每条绑定到 ToastContainer 的 ItemsControl，到期或点 × 后从集合移除。
/// </summary>
public sealed class ToastItem : ViewModelBase
{
    private bool _isClosing;

    public NotifySeverity Severity { get; init; }
    public string Title { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
    public DateTime Timestamp { get; init; } = DateTime.Now;

    /// <summary>Severity 对应的 Segoe Fluent Icons 字形码点。</summary>
    public string Glyph => Severity switch
    {
        NotifySeverity.Success => "\uE73E",   // 勾
        NotifySeverity.Warning => "\uE7BA",   // 感叹号三角
        NotifySeverity.Error => "\uEA39",     // 红叉圆
        _ => "\uE946",                         // 信息 i
    };

    /// <summary>是否正在关闭（驱动淡出动画）。</summary>
    public bool IsClosing
    {
        get => _isClosing;
        set => Set(ref _isClosing, value);
    }

    public ICommand CloseCmd { get; }

    public ToastItem(Action<ToastItem> onClose)
    {
        CloseCmd = new RelayCommand(() => onClose(this));
    }
}
