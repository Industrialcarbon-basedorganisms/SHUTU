using System.Windows;
using Prism.Mvvm;
using Prism.Commands;

namespace PlcHmi.Framework.UI.ViewModels;

/// <summary>
/// 登录状态机。
/// </summary>
public enum LoginStatus
{
    /// <summary>未连接（初始状态/断开后）。</summary>
    Disconnected,
    /// <summary>正在连接/鉴权中。</summary>
    Connecting,
    /// <summary>已连接（鉴权通过）。</summary>
    Connected,
    /// <summary>鉴权被拒绝（密钥不匹配等）。</summary>
    Rejected,
    /// <summary>连接失败（服务器不可达）。</summary>
    Failed,
}

/// <summary>
/// 登录页面 ViewModel —— 框架级可复用组件。
///
/// 设计理念：
///   框架层不知道具体连接方式（TouchSocket / 自研 / OPC UA 等），
///   只提供表单 + 状态机 + 连接委托注入。
///   宿主应用提供 ConnectCallback 委托，负责创建实际连接并返回结果。
///
/// 数据流：
///   用户输入 Host/Port/Secret → 点击"连接"
///     → ConnectCommand 调用 ConnectCallback(host, port, secret)
///       → 宿主应用创建连接，返回 true/false
///         → true: Status=Connected，触发 LoginSucceeded 事件
///         → false: Status=Rejected/Failed，显示错误信息
/// </summary>
public sealed class LoginViewModel : BindableBase
{
    private string _host = "127.0.0.1";
    private int _port = 9000;
    private string _secret = string.Empty;
    private LoginStatus _status = LoginStatus.Disconnected;
    private string _errorMessage = string.Empty;
    private bool _isBusy;

    /// <summary>
    /// 连接委托：宿主应用注入。
    /// 参数：(host, port, secret)，返回 (success, error)。
    /// 框架层不关心内部如何建连——TouchSocket/OPC UA/其他均可。
    /// </summary>
    public Func<string, int, string, Task<(bool Success, string? Error)>>? ConnectCallback { get; set; }

    /// <summary>登录成功事件。宿主可订阅后切换到主界面。</summary>
    public event EventHandler? LoginSucceeded;

    /// <summary>服务器地址。</summary>
    public string Host
    {
        get => _host;
        set => SetProperty(ref _host, value);
    }

    /// <summary>服务器端口。</summary>
    public int Port
    {
        get => _port;
        set => SetProperty(ref _port, value);
    }

    /// <summary>共享密钥（可空=无鉴权）。</summary>
    public string Secret
    {
        get => _secret;
        set => SetProperty(ref _secret, value);
    }

    /// <summary>当前登录状态。</summary>
    public LoginStatus Status
    {
        get => _status;
        private set
        {
            if (SetProperty(ref _status, value))
            {
                RaisePropertyChanged(nameof(CanConnect));
                RaisePropertyChanged(nameof(StatusText));
                RaisePropertyChanged(nameof(StatusColor));
            }
        }
    }

    /// <summary>错误信息（鉴权失败/连接失败时显示）。</summary>
    public string ErrorMessage
    {
        get => _errorMessage;
        private set => SetProperty(ref _errorMessage, value);
    }

    /// <summary>是否正在连接中（禁用按钮防止重复提交）。</summary>
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
                RaisePropertyChanged(nameof(CanConnect));
        }
    }

    /// <summary>连接按钮是否可用（非 Connecting 状态且非忙）。</summary>
    public bool CanConnect => !IsBusy && Status != LoginStatus.Connecting;

    /// <summary>状态文本（供 UI 绑定显示）。</summary>
    public string StatusText => Status switch
    {
        LoginStatus.Disconnected => "未连接",
        LoginStatus.Connecting => "正在连接…",
        LoginStatus.Connected => "已连接",
        LoginStatus.Rejected => "鉴权被拒绝",
        LoginStatus.Failed => "连接失败",
        _ => "未知",
    };

    /// <summary>状态颜色（供 UI 绑定着色）。</summary>
    public string StatusColor => Status switch
    {
        LoginStatus.Connected => "#2E8B57",     // 绿
        LoginStatus.Connecting => "#1F6F8B",     // 蓝
        LoginStatus.Rejected => "#CC4444",       // 红
        LoginStatus.Failed => "#CC4444",         // 红
        _ => "#8895A2",                           // 灰
    };

    /// <summary>连接命令。</summary>
    public DelegateCommand ConnectCommand { get; }

    public LoginViewModel()
    {
        ConnectCommand = new DelegateCommand(ExecuteConnect, () => CanConnect)
            .ObservesProperty(() => CanConnect);
    }

    private async void ExecuteConnect()
    {
        if (IsBusy || Status == LoginStatus.Connecting) return;

        IsBusy = true;
        Status = LoginStatus.Connecting;
        ErrorMessage = string.Empty;

        try
        {
            if (ConnectCallback is null)
            {
                Status = LoginStatus.Failed;
                ErrorMessage = "未配置连接回调（ConnectCallback 为 null）";
                return;
            }

            var (success, error) = await ConnectCallback(Host, Port, Secret).ConfigureAwait(true);

            if (success)
            {
                Status = LoginStatus.Connected;
                LoginSucceeded?.Invoke(this, EventArgs.Empty);
            }
            else
            {
                // 有明确错误信息（如"密钥不匹配"）→ Rejected；无信息（如网络不通）→ Failed
                Status = string.IsNullOrEmpty(error) ? LoginStatus.Failed : LoginStatus.Rejected;
                ErrorMessage = error ?? "连接失败，请检查服务器地址和网络";
            }
        }
        catch (Exception ex)
        {
            Status = LoginStatus.Failed;
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
