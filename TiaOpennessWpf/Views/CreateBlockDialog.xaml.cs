using System.Windows;
using System.Windows.Controls;
using TiaOpennessWpf.ViewModels;

namespace TiaOpennessWpf.Views;

public partial class CreateBlockDialog : UserControl
{
    public CreateBlockDialog()
    {
        InitializeComponent();
        DataContext = new CreateBlockDialogViewModel();
        HookCreated();
    }

    public CreateBlockDialog(CreateBlockDialogViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        HookCreated();
    }

    private CreateBlockDialogViewModel Vm => (CreateBlockDialogViewModel)DataContext;

    // 保存订阅委托，关闭时反注册，避免对话框关闭后 VM 仍持有对本控件的引用。
    private System.ComponentModel.PropertyChangedEventHandler? _createdHandler;

    /// <summary>监听 VM 的 Created 属性，创建成功后自动关闭对话框。</summary>
    private void HookCreated()
    {
        _createdHandler = (_, e) =>
        {
            if (e.PropertyName == nameof(CreateBlockDialogViewModel.Created) && Vm.Created)
            {
                CloseHost(true);
            }
        };
        Vm.PropertyChanged += _createdHandler;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        CloseHost(false);
    }

    /// <summary>关闭承载本控件的窗口（BaseDialog / Window）。</summary>
    private void CloseHost(bool dialogResult)
    {
        if (_createdHandler != null)
        {
            Vm.PropertyChanged -= _createdHandler;
            _createdHandler = null;
        }
        var w = Window.GetWindow(this);
        if (w != null)
        {
            try { w.DialogResult = dialogResult; } catch { }
            w.Close();
        }
    }
}

