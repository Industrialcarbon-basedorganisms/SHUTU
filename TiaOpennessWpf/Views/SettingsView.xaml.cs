using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TiaOpennessWpf.ViewModels;

namespace TiaOpennessWpf.Views;

public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
    }

    // 数据上下文由 Prism ViewModelLocator 自动绑定为 SettingsViewModel 单例。
    // "应用并连接"动作在 SettingsView 初始化时绑定到共享的 MainViewModel。
    protected override void OnInitialized(EventArgs e)
    {
        base.OnInitialized(e);
        if (DataContext is SettingsViewModel vm)
            vm.BindApplyAction(App.MainVm);
    }

    // 仅允许输入数字（保留天数是 0-365 整数）。
    // 避免 WPF 双向绑定到 int 时，非数字字符静默失败让用户以为保存了实际未生效。
    private void LogRetentionBox_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        e.Handled = !int.TryParse(e.Text, out _);
    }

    // 拦截粘贴：剪贴板内容必须全是数字才允许粘贴
    private void LogRetentionBox_Pasting(object sender, DataObjectPastingEventArgs e)
    {
        if (e.DataObject.GetDataPresent(DataFormats.Text))
        {
            var text = e.DataObject.GetData(DataFormats.Text) as string;
            if (text == null || !int.TryParse(text, out _))
            {
                e.CancelCommand();
            }
        }
        else
        {
            e.CancelCommand();
        }
    }
}
