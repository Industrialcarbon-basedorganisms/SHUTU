using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TiaOpennessWpf.ViewModels;

namespace TiaOpennessWpf.Views;

/// <summary>
/// 通用操作弹窗：接收 OperationDialogViewModel，动态渲染字段列表。
/// 仿 AddPlcWindow 的自定义窗口模式（WindowChrome + 圆角边框 + 局部遮罩）。
/// </summary>
public partial class OperationDialog : Window
{
    private OperationDialogViewModel Vm => (OperationDialogViewModel)DataContext!;

    public OperationDialog(OperationDialogViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;

        // 键盘快捷键（标准桌面习惯）：
        // - Esc：取消并关闭
        // - Enter：触发执行（含校验必填字段）
        //   豁免：焦点在 ComboBox（用户确认下拉选项）、多行 TextBox（换行）上时让出，
        //   避免用户在选下拉/换行时误触发不可逆的 TIA 操作（删除/下载/擦除等）。
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();
            }
            else if (e.Key == Key.Enter)
            {
                // ComboBox 焦点下 Enter 是确认下拉选项，不触发执行
                if (Keyboard.FocusedElement is ComboBox) return;
                // 多行文本框里 Enter 用于换行，不触发执行
                if (Keyboard.FocusedElement is TextBox tb && tb.AcceptsReturn) return;
                e.Handled = true;
                Execute_Click(this, new RoutedEventArgs());
            }
        };
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();

    private void Execute_Click(object sender, RoutedEventArgs e)
    {
        // 把密码框的值同步回字段（PasswordBox 不支持双向绑定）
        SyncPasswordBoxes();

        // 校验必填字段
        foreach (var f in Vm.Fields)
        {
            if (f.IsRequired && string.IsNullOrWhiteSpace(f.Value))
            {
                Vm.ErrorText = "请填写：" + f.Label;
                return;
            }
        }

        // 关闭弹窗，由调用方（OperationListViewModelBase）读取字段值后执行
        DialogResult = true;
        Close();
    }

    /// <summary>遍历字段容器，把 PasswordBox 的密码同步到对应的 DialogField.Value。</summary>
    private void SyncPasswordBoxes()
    {
        // 通过视觉树找到所有 PasswordBox，用其所在 DataContext（DialogField）的 Key 匹配
        var pwdBoxes = FindVisualChildren<PasswordBox>(this);
        foreach (var pb in pwdBoxes)
        {
            if (pb.DataContext is DialogField df && df.IsPassword)
            {
                df.Value = pb.Password;
            }
        }
    }

    /// <summary>密码框值变更时立即同步到字段。</summary>
    private void PwdBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (sender is PasswordBox pb && pb.DataContext is DialogField df && df.IsPassword)
        {
            df.Value = pb.Password;
        }
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject depObj) where T : DependencyObject
    {
        if (depObj == null) yield break;
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(depObj); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(depObj, i);
            if (child is T t) yield return t;
            foreach (var grandChild in FindVisualChildren<T>(child))
                yield return grandChild;
        }
    }
}
