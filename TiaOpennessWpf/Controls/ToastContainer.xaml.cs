using System.Windows.Controls;
using TiaOpennessWpf.Services;
using TiaOpennessWpf.ViewModels;

namespace TiaOpennessWpf.Controls;

/// <summary>
/// Toast 通知浮层容器：绑定全局单例 NotificationService.Toasts。
/// 由 MainWindow 挂载到内容区右上角（ZIndex=150，浮在内容上、弹窗下）。
/// </summary>
public partial class ToastContainer : UserControl
{
    public ToastContainer()
    {
        InitializeComponent();
        // 直接绑定全局单例，无需外部赋值 DataContext
        Toasts = NotificationService.Instance.Toasts;
    }

    /// <summary>当前 Toast 队列（UI 绑定源）。</summary>
    public System.Collections.ObjectModel.ObservableCollection<ToastItem> Toasts { get; }
}
