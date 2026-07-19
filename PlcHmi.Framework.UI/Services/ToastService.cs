using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace PlcHmi.Framework.UI.Services;

/// <summary>
/// 框架级全局 Toast 通知服务。
/// 在主窗口 ContentRendered 时调用 <see cref="Initialize(DependencyObject)"/> 挂载容器，
/// 之后任意页面用 <see cref="Show(string, ToastLevel)"/> 显示提示（2 秒自动消失）。
/// </summary>
public static class ToastService
{
    // ---- 样式常量 ----
    private const double ToastMargin = 24.0;
    private const double ToastFontSize = 13.0;
    private const double ToastCornerRadius = 8.0;
    private const int ToastZIndex = 9999;
    private const int AnimInMs = 150;
    private const int AnimOutMs = 120;
    private const double ToastStackGap = 48.0;  // 堆叠间距（含 Toast 高度+边距）

    // 级别色（ARGB，带透明度前缀 E8）
    private const string ColorSuccess = "#E816A34A";
    private const string ColorWarning = "#E8D97706";
    private const string ColorError   = "#E8DC2626";
    private const string ColorInfo    = "#E8374760";

    // ---- 并发队列 ----
    private const int MaxVisibleToasts = 3;
    private static readonly List<ActiveToast> _activeToasts = new();
    private static Panel? _hostPanel;

    /// <summary>初始化 Toast 容器宿主（通常是主窗口的 RootGrid）。</summary>
    public static void Initialize(DependencyObject rootContainer)
    {
        _hostPanel = FindVisualChild<Panel>(rootContainer);
    }

    /// <summary>直接传入 Panel 宿主，跳过可视化树查找。</summary>
    public static void Initialize(Panel hostPanel)
    {
        _hostPanel = hostPanel;
    }

    /// <summary>显示 Toast 消息。</summary>
    /// <param name="message">消息内容</param>
    /// <param name="level">级别：Info（蓝）/ Success（绿）/ Warning（橙）/ Error（红）</param>
    /// <param name="durationSeconds">显示时长（秒），默认 2</param>
    public static void Show(string message, ToastLevel level = ToastLevel.Info, double durationSeconds = 2)
    {
        if (_hostPanel is null)
        {
            // 宿主未初始化（如自动化测试/后台/过早调用），静默记录避免模态对话框阻塞线程
            System.Diagnostics.Debug.WriteLine($"[Toast] 宿主未初始化，消息未显示: {message}");
            return;
        }

        var uiThread = _hostPanel.Dispatcher;
        if (!uiThread.CheckAccess())
        {
            uiThread.BeginInvoke(() => Show(message, level, durationSeconds));
            return;
        }

        // 超出最大堆叠数：立即移除最早的一条
        while (_activeToasts.Count >= MaxVisibleToasts)
            RemoveToastImmediately(_activeToasts[0]);

        // 背景色按级别选择
        var bgColor = level switch
        {
            ToastLevel.Success => ColorSuccess,
            ToastLevel.Warning => ColorWarning,
            ToastLevel.Error   => ColorError,
            _                  => ColorInfo,
        };

        var icon = level switch
        {
            ToastLevel.Success => "\u2714",  // ✔
            ToastLevel.Warning => "\u26A0",  // ⚠
            ToastLevel.Error   => "\u2715",  // ✕
            _                  => "\u2139",  // ℹ
        };

        var toast = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, ToastMargin, ToastMargin),
            Padding = new Thickness(16, 10, 16, 10),
            CornerRadius = new CornerRadius(ToastCornerRadius),
            Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(bgColor)),
            IsHitTestVisible = false,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(0.9, 0.9),
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = Colors.Black, BlurRadius = 12, ShadowDepth = 2, Opacity = 0.3,
            },
        };

        var contentPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
        };
        contentPanel.Children.Add(new TextBlock
        {
            Text = icon + "  ",
            FontSize = ToastFontSize,
            Foreground = Brushes.White,
            VerticalAlignment = VerticalAlignment.Center,
        });
        contentPanel.Children.Add(new TextBlock
        {
            Text = message,
            FontSize = ToastFontSize,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
            VerticalAlignment = VerticalAlignment.Center,
        });
        toast.Child = contentPanel;

        // 加入宿主面板的最后一层
        Panel.SetZIndex(toast, ToastZIndex);
        _hostPanel.Children.Add(toast);

        // 入场动画：缩放 0.9→1.0
        var scaleIn = new DoubleAnimation(0.9, 1.0, TimeSpan.FromMilliseconds(AnimInMs))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        ((ScaleTransform)toast.RenderTransform).BeginAnimation(ScaleTransform.ScaleXProperty, scaleIn);
        ((ScaleTransform)toast.RenderTransform).BeginAnimation(ScaleTransform.ScaleYProperty, scaleIn);

        // 定时淡出移除
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(durationSeconds) };
        var active = new ActiveToast(toast, timer);
        _activeToasts.Add(active);
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            AnimateOutAndRemove(active);
        };
        timer.Start();

        // 重新布局所有 Toast 的垂直堆叠位置
        RelayoutToasts();
    }

    /// <summary>
    /// 重新计算所有活跃 Toast 的 Margin，使它们从底部向上垂直堆叠。
    /// </summary>
    private static void RelayoutToasts()
    {
        // 测量排序后逐个设置底部偏移
        for (int i = 0; i < _activeToasts.Count; i++)
        {
            // 索引 0 是最早的（在底部），后面的逐层往上叠
            var offsetFromBottom = ToastMargin + i * (ToastStackGap);
            _activeToasts[i].Border.Margin = new Thickness(0, 0, ToastMargin, offsetFromBottom);
        }
    }

    /// <summary>播放退出动画（淡出 + 缩小），动画结束后从父容器移除。</summary>
    private static void AnimateOutAndRemove(ActiveToast active)
    {
        _activeToasts.Remove(active);

        if (_hostPanel is null)
            return;

        var toast = active.Border;
        var transform = (ScaleTransform)toast.RenderTransform;

        var fadeOut = new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(AnimOutMs))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
        };
        var scaleOut = new DoubleAnimation(transform.ScaleX, 0.9, TimeSpan.FromMilliseconds(AnimOutMs))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
        };

        fadeOut.Completed += (_, _) =>
        {
            _hostPanel.Children.Remove(toast);
            RelayoutToasts();
        };

        toast.BeginAnimation(UIElement.OpacityProperty, fadeOut);
        transform.BeginAnimation(ScaleTransform.ScaleXProperty, scaleOut);
        transform.BeginAnimation(ScaleTransform.ScaleYProperty, scaleOut);
    }

    /// <summary>立即移除指定 Toast（无动画），用于超出堆叠上限时。</summary>
    private static void RemoveToastImmediately(ActiveToast active)
    {
        _activeToasts.Remove(active);
        active.Timer.Stop();
        if (_hostPanel is not null)
            _hostPanel.Children.Remove(active.Border);
    }

    /// <summary>在可视化树中查找第一个指定类型的子元素。</summary>
    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T result) return result;
            var found = FindVisualChild<T>(child);
            if (found is not null) return found;
        }
        return null;
    }
}

/// <summary>
/// 一条活跃的 Toast 及其定时器。
/// </summary>
internal sealed record ActiveToast(Border Border, DispatcherTimer Timer);

/// <summary>Toast 消息级别。</summary>
public enum ToastLevel
{
    /// <summary>普通信息（蓝色）</summary>
    Info,
    /// <summary>成功（绿色）</summary>
    Success,
    /// <summary>警告（橙色）</summary>
    Warning,
    /// <summary>错误（红色）</summary>
    Error,
}
