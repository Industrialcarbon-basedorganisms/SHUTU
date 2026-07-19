using System.Windows;
using System.Windows.Controls;
using TiaOpennessWpf.ViewModels;

namespace TiaOpennessWpf.Views;

/// <summary>
/// 添加 PLC CPU 弹窗：从硬件配置页“添加 PLC”按钮呼出。内置硬件目录树，选中 CPU 后自动带入
/// 类型标识符/订货号，点「添加并选中」调用 tia_add_device（目录选中）或 tia_add_plc（手动 MLFB）。
/// </summary>
public partial class AddPlcWindow : Window
{
    private readonly HardwareViewModel _vm;

    public AddPlcWindow(HardwareViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // 在窗口完全渲染后再触发自动加载，避免过早调用导致命令被吞掉。
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _vm.ShowAllCmd.Execute(null);
        }), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();

    private void TreeView_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is HardwareTreeNode node)
            _vm.SelectedTreeNode = node;
    }

    private async void Add_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            // 成功添加后才关闭弹窗；失败时保留窗口让用户修改参数重试。
            bool ok = await _vm.TryAddPlcAsync();
            if (ok) Close();
        }
        catch (Exception ex)
        {
            // 防止 async void 异常冒泡到 Dispatcher 触发全局崩溃弹窗；失败信息已由 VM 层提示，此处仅兜底。
            System.Diagnostics.Debug.WriteLine("AddPlcWindow.Add_Click 异常（已吸收）: " + ex);
        }
    }
}
