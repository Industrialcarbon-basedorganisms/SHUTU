using System.Windows;

namespace TiaOpennessWpf.Views;

/// <summary>
/// FluentMessageBox 的 XAML 代码后置（极简）。
/// 主逻辑在 Services/FluentMessageBox.cs（共享 partial class）。
/// </summary>
public partial class FluentMessageBox
{
    public FluentMessageBox()
    {
        InitializeComponent();
    }

    private void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();
}
