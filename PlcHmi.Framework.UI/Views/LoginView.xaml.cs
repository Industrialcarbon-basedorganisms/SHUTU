using System.Windows;
using System.Windows.Controls;
using PlcHmi.Framework.UI.Services;
using PlcHmi.Framework.UI.ViewModels;

namespace PlcHmi.Framework.UI.Views;

/// <summary>
/// 登录/连接服务器页面 —— 框架级可复用 UserControl。
///
/// 嵌入方式：
///   &lt;ui:LoginView x:Name="LoginPanel" /&gt;
///   // code-behind 注入连接委托和初始值：
///   LoginPanel.SetInitialValues(host, port, secret);
///   LoginPanel.SetConnectCallback(async (h, p, s) => { ... });
///   LoginPanel.LoginSucceeded += (s, e) => { /* 切换到主界面 */ };
///
/// 框架层不知道具体连接方式（TouchSocket/OPC UA/自研等），
/// 只提供表单 UI + 状态显示，宿主应用通过委托注入连接逻辑。
/// </summary>
public partial class LoginView : UserControl
{
    private readonly LoginViewModel _viewModel = new();

    public LoginView()
    {
        InitializeComponent();
        TouchScrollHelper.EnableTouchScroll(LayoutRoot);
        LayoutRoot.DataContext = _viewModel;
    }

    /// <summary>设置表单初始值（从配置预填）。</summary>
    public void SetInitialValues(string host, int port, string? secret)
    {
        _viewModel.Host = host;
        _viewModel.Port = port;
        _viewModel.Secret = secret ?? string.Empty;
    }

    /// <summary>注入连接委托（宿主应用负责实际建连）。</summary>
    public void SetConnectCallback(Func<string, int, string, Task<(bool Success, string? Error)>> callback)
        => _viewModel.ConnectCallback = callback;

    /// <summary>登录成功事件（透传 ViewModel 事件）。</summary>
    public event EventHandler LoginSucceeded
    {
        add => _viewModel.LoginSucceeded += value;
        remove => _viewModel.LoginSucceeded -= value;
    }
}
