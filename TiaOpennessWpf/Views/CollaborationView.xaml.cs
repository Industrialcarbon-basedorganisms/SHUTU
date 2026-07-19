using System.Windows;
using System.Windows.Controls;
using TiaOpennessWpf.ViewModels;

namespace TiaOpennessWpf.Views;

public partial class CollaborationView : UserControl
{
    public CollaborationView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // PasswordBox.Password 不是依赖属性，无法双向绑定；在 PasswordChanged 时推回 ViewModel。
        UserPwBox.PasswordChanged += UserPwBox_PasswordChanged;
        OpcUaPwBox.PasswordChanged += OpcUaPwBox_PasswordChanged;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        // 取消订阅，避免反复导航进出导致的重复订阅与 VM 引用泄漏。
        UserPwBox.PasswordChanged -= UserPwBox_PasswordChanged;
        OpcUaPwBox.PasswordChanged -= OpcUaPwBox_PasswordChanged;
    }

    private void UserPwBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is CollaborationViewModel vm)
            vm.UserPassword = UserPwBox.Password;
    }

    private void OpcUaPwBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is CollaborationViewModel vm)
            vm.OpcUaPassword = OpcUaPwBox.Password;
    }
}
