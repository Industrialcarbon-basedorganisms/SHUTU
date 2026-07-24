using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace TiaOpennessWpf.Views;

/// <summary>
/// 通用对话框宿主：复用 OperationDialog / AddPlcWindow 的圆角 + 标题栏 + 遮罩风格，
/// 承载任意 UserControl（如被降级的二级页面），避免每类弹窗各写一套样式。
/// 被承载的页面使用 prism:ViewModelLocator.AutoWireViewModel，会在加载时自动获得对应 VM。
/// </summary>
public partial class BaseDialog : Window
{
    public static readonly DependencyProperty ChildProperty =
        DependencyProperty.Register(nameof(Child), typeof(UIElement), typeof(BaseDialog), new PropertyMetadata(null));

    /// <summary>对话框内容（任意 UIElement，通常是一个页面 UserControl）。</summary>
    public UIElement? Child
    {
        get => (UIElement?)GetValue(ChildProperty);
        set => SetValue(ChildProperty, value);
    }

    public BaseDialog(string title, UIElement child, double width = 820, double height = 600)
    {
        InitializeComponent();
        Title = title;
        Child = child;
        Width = width;
        Height = height;
        Owner = Application.Current.MainWindow;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        // 不使用 Topmost=true：它会让弹窗强制悬浮在所有窗口（含其他软件）之上。
        // 设置 Owner 后 WPF 模态对话框自然保持在所有者窗口之上。

        // Esc 关闭对话框（标准桌面习惯）。
        // Enter 不在此处统一处理：弹窗内的"执行/确认"按钮的 IsDefault=true 会自动响应 Enter，
        // 在此统一关闭反而会与按钮逻辑冲突。
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; Close(); }
        };
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
