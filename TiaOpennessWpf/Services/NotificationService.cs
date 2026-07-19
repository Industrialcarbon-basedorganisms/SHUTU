using System.Collections.ObjectModel;
using System.Windows.Threading;
using TiaOpennessWpf.ViewModels;

namespace TiaOpennessWpf.Services;

/// <summary>
/// INotificationService 默认实现：单例。
/// 维护 Toast 队列（右上角浮层）。
/// 自动消失用 DispatcherTimer 控制，到期后从集合移除并触发淡出动画。
/// </summary>
public sealed class NotificationService : INotificationService
{
    /// <summary>单例（供未走 DI 的旧代码直接访问；新代码优先用容器注入）。</summary>
    public static NotificationService Instance { get; } = new();

    /// <summary>当前活跃的 Toast 列表（UI 绑定）。最多保留 5 条，超出移除最旧的。</summary>
    public ObservableCollection<ToastItem> Toasts { get; } = new();

    private const int MaxToasts = 5;

    public void Info(string message, string? title = null) => AddToast(NotifySeverity.Info, message, title);
    public void Success(string message, string? title = null) => AddToast(NotifySeverity.Success, message, title);
    public void Warning(string message, string? title = null) => AddToast(NotifySeverity.Warning, message, title);
    public void Error(string message, string? title = null) => AddToast(NotifySeverity.Error, message, title);

    private void AddToast(NotifySeverity severity, string message, string? title)
    {
        // 必须在 UI 线程操作集合
        if (System.Windows.Application.Current?.Dispatcher != null
            && !System.Windows.Application.Current.Dispatcher.CheckAccess())
        {
            System.Windows.Application.Current.Dispatcher.BeginInvoke(
                new Action(() => AddToast(severity, message, title)));
            return;
        }

        var toast = new ToastItem(RemoveToast)
        {
            Severity = severity,
            Title = title ?? DefaultTitle(severity),
            Message = message,
        };
        Toasts.Add(toast);

        // 超出上限：移除最旧（首个非 IsClosing 的）
        while (Toasts.Count > MaxToasts)
        {
            var oldest = Toasts.FirstOrDefault(t => !t.IsClosing);
            if (oldest == null) break;
            Toasts.Remove(oldest);
        }

        // 自动消失计时
        var duration = AutoDismissMs(severity);
        var timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(duration),
        };
        timer.Tick += (_, _) =>
        {
            try { timer.Stop(); RemoveToast(toast); }
            catch { /* 忽略 UI 回收集偶发异常 */ }
        };
        timer.Start();
    }

    private void RemoveToast(ToastItem toast)
    {
        if (System.Windows.Application.Current?.Dispatcher != null
            && !System.Windows.Application.Current.Dispatcher.CheckAccess())
        {
            System.Windows.Application.Current.Dispatcher.BeginInvoke(new Action(() => RemoveToast(toast)));
            return;
        }
        if (!Toasts.Contains(toast)) return;
        // 触发淡出动画后再移除（给 UI 0.25s 动画时间）
        toast.IsClosing = true;
        var cleanup = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
        cleanup.Tick += (_, _) =>
        {
            try { cleanup.Stop(); Toasts.Remove(toast); }
            catch { /* 忽略 UI 回收集偶发异常 */ }
        };
        cleanup.Start();
    }

    private static int AutoDismissMs(NotifySeverity severity) => severity switch
    {
        NotifySeverity.Success => 3500,
        NotifySeverity.Info => 4000,
        NotifySeverity.Warning => 5000,
        NotifySeverity.Error => 7000,
        _ => 4000,
    };

    private static string DefaultTitle(NotifySeverity severity) => severity switch
    {
        NotifySeverity.Success => "成功",
        NotifySeverity.Warning => "提示",
        NotifySeverity.Error => "错误",
        _ => "信息",
    };
}
