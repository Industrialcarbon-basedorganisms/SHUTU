using System.Diagnostics;
using System.Windows.Controls;
using System.Windows.Documents;

namespace TiaOpennessWpf.Views;

public partial class AboutView : UserControl
{
    public AboutView() => InitializeComponent();

    /// <summary>点击邮箱超链接：用默认邮件客户端打开 mailto。</summary>
    private void Email_RequestNavigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch { /* 无邮件客户端时静默忽略 */ }
        e.Handled = true;
    }
}
