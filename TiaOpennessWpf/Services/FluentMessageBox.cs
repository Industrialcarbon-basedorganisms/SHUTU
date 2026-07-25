using System.Windows;
using System.Windows.Media;
using MaterialDesignThemes.Wpf;
using TiaOpennessWpf.Services;

namespace TiaOpennessWpf.Views;

/// <summary>
/// Fluent 风格消息框：替代原生 MessageBox，复用 OperationDialog 的 WindowChrome 圆角风格。
/// 用于"错误详情"（需用户阅读）和"确认操作"（需用户决策）等必须阻塞的场景。
/// 成功/信息类提示请用 INotificationService（Toast）。
/// </summary>
public sealed partial class FluentMessageBox : Window
{
    /// <summary>按钮组合样式。</summary>
    public enum Buttons
    {
        /// <summary>仅「确定」按钮（用于纯提示/错误详情）。</summary>
        OK,
        /// <summary>「是」「否」按钮（用于确认操作）。</summary>
        YesNo,
        /// <summary>「确定」「取消」按钮。</summary>
        OKCancel,
    }

    // 构造与 InitializeComponent 由 Views/FluentMessageBox.xaml.cs 的 partial 部分负责。

    /// <summary>
    /// 显示 Fluent 风格消息框，阻塞直到用户响应。
    /// </summary>
    /// <param name="message">消息正文（支持多行）。</param>
    /// <param name="title">标题（可选，默认按 severity 取默认标题）。</param>
    /// <param name="severity">严重级别（决定图标和色条）。</param>
    /// <param name="buttons">按钮组合。</param>
    /// <param name="primaryText">主按钮自定义文字（可选，如「继续等待」），不传用默认「确定/是」。</param>
    /// <param name="secondaryText">副按钮自定义文字（可选，如「停止等待」），不传用默认「取消/否」。</param>
    public static MessageBoxResult Show(
        string message,
        string? title = null,
        NotifySeverity severity = NotifySeverity.Warning,
        Buttons buttons = Buttons.OK,
        string? primaryText = null,
        string? secondaryText = null)
    {
        var box = new FluentMessageBox();
        // 设置 Owner：优先取当前活动窗口（可能是主窗口或已打开的弹窗），
        // 确保消息框显示在正确的所有者之上。不使用 Topmost=true 避免遮挡其他软件。
        var ownerWin = Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
                      ?? Application.Current?.MainWindow;
        box.Owner = ownerWin;
        box.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        box.TitleText.Text = title ?? DefaultTitle(severity);
        box.MessageText.Text = message;
        box.IconGlyph.Kind = severity switch
        {
            NotifySeverity.Success => PackIconKind.CheckCircle,
            NotifySeverity.Warning => PackIconKind.Alert,
            NotifySeverity.Error => PackIconKind.CloseCircle,
            _ => PackIconKind.Information,
        };
        box.IconGlyph.Foreground = severity switch
        {
            NotifySeverity.Success => FindBrush("StatusGoodBrush"),
            NotifySeverity.Warning => FindBrush("StatusWaitingBrush"),
            NotifySeverity.Error => FindBrush("StatusBadBrush"),
            _ => FindBrush("AccentBrush"),
        };
        box.AccentBar.Background = box.IconGlyph.Foreground;

        // 配置按钮（primaryText/secondaryText 可覆盖默认文字，如「继续等待/停止等待」）
        if (buttons == Buttons.OK)
        {
            box.SecondaryBtn.Visibility = Visibility.Collapsed;
            box.PrimaryBtn.Content = primaryText ?? "确定";
            box.PrimaryBtn.Click += (_, _) => { box.DialogResult = true; box.Close(); };
        }
        else if (buttons == Buttons.YesNo)
        {
            box.SecondaryBtn.Content = secondaryText ?? "否";
            box.SecondaryBtn.Click += (_, _) => { box.DialogResult = false; box.Close(); };
            box.PrimaryBtn.Content = primaryText ?? "是";
            box.PrimaryBtn.Click += (_, _) => { box.DialogResult = true; box.Close(); };
        }
        else // OKCancel
        {
            box.SecondaryBtn.Content = secondaryText ?? "取消";
            box.SecondaryBtn.Click += (_, _) => { box.DialogResult = false; box.Close(); };
            box.PrimaryBtn.Content = primaryText ?? "确定";
            box.PrimaryBtn.Click += (_, _) => { box.DialogResult = true; box.Close(); };
        }

        // 键盘快捷键：Esc=取消/否/关闭，Enter=确定/是。
        // - OK 模式（错误详情/警告阅读）：Esc 直接关闭，但不绑 Enter —— 用户阅读时按 Enter
        //   不应意外关掉对话框，必须显式点「确定」
        // - YesNo/OKCancel 模式（需决策）：Esc=false（否/取消），Enter=true（是/确定）
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape)
            {
                e.Handled = true;
                if (buttons == Buttons.OK) box.Close();
                else { box.DialogResult = false; box.Close(); }
            }
            else if (e.Key == System.Windows.Input.Key.Enter && buttons != Buttons.OK)
            {
                // OK 模式不绑 Enter（避免阅读时误关），仅决策类对话框 Enter=主操作
                e.Handled = true;
                box.DialogResult = true;
                box.Close();
            }
        };

        // 与 BaseDialog/OperationDialog 一致：弹出时给主窗铺遮罩，观感统一。
        // 嵌套场景（弹窗之上再弹消息框）关闭时恢复原遮罩状态而非直接清除。
        var mainVm = Application.Current?.MainWindow?.DataContext as ViewModels.MainViewModel;
        var hadMask = mainVm?.IsDialogOpen ?? false;
        if (mainVm != null) mainVm.IsDialogOpen = true;
        bool? result;
        try { result = box.ShowDialog(); }
        finally { if (mainVm != null) mainVm.IsDialogOpen = hadMask; }
        // OK 模式总返回 OK；YesNo/OKCancel 按 DialogResult 映射
        return buttons switch
        {
            Buttons.OK => MessageBoxResult.OK,
            Buttons.YesNo => result == true ? MessageBoxResult.Yes : MessageBoxResult.No,
            _ => result == true ? MessageBoxResult.OK : MessageBoxResult.Cancel,
        };
    }

    private static Brush FindBrush(string key) =>
        Application.Current.TryFindResource(key) as Brush ?? Brushes.Gray;

    private static string DefaultTitle(NotifySeverity severity) => severity switch
    {
        NotifySeverity.Success => "成功",
        NotifySeverity.Warning => "提示",
        NotifySeverity.Error => "错误",
        _ => "信息",
    };
}
