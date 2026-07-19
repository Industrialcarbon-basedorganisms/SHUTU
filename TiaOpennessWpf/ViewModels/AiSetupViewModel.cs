using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Input;
using TiaOpennessWpf.Services;

namespace TiaOpennessWpf.ViewModels;

/// <summary>
/// 「AI 客户端配置」向导视图模型：展示各 AI 软件如何连接枢途的 MCP 服务器。
/// 自动用当前程序的 TiaOpennessMcp.exe 真实路径生成配置，一键复制，避免用户手改路径出错。
/// </summary>
public sealed class AiSetupViewModel : ViewModelBase
{
    private readonly MainViewModel _main;
    private AiClientInfo? _selectedClient;
    private Services.McpTransport _selectedTransport = Services.McpTransport.Stdio;

    public AiSetupViewModel() : this(App.MainVm) { }

    public AiSetupViewModel(MainViewModel main)
    {
        _main = main;
        // 先创建命令（避免 SelectedClient setter 触发 RaiseCanExecuteChanged 时命令为 null）
        CopyConfigCmd = new RelayCommand(CopyConfig, () => SelectedClient != null);
        OpenConfigDirCmd = new RelayCommand(OpenConfigDir, () => CanOpenConfigDir);
        // 再填客户端列表并选中第一个（setter 里访问命令已就绪）
        foreach (var c in Services.AiClientConfigService.Clients)
            Clients.Add(c);
        SelectedClient = Clients.Count > 0 ? Clients[0] : null;
    }

    /// <summary>支持的 AI 客户端列表。</summary>
    public ObservableCollection<AiClientInfo> Clients { get; } = new();

    /// <summary>当前选中的客户端。</summary>
    public AiClientInfo? SelectedClient
    {
        get => _selectedClient;
        set
        {
            if (Set(ref _selectedClient, value))
            {
                // 切换客户端时，自动选中它支持的第一个传输方式（通常 stdio 优先）
                if (_selectedClient != null && _selectedClient.SupportedTransports.Count > 0)
                {
                    var first = _selectedClient.SupportedTransports[0];
                    if (_selectedTransport != first)
                    {
                        _selectedTransport = first;
                        OnPropertyChanged(nameof(IsStdioSelected));
                        OnPropertyChanged(nameof(IsSseSelected));
                        OnPropertyChanged(nameof(IsHttpSelected));
                    }
                }
                OnPropertyChanged(nameof(HasMultipleTransports));
                OnPropertyChanged(nameof(SupportsStdio));
                OnPropertyChanged(nameof(SupportsSse));
                OnPropertyChanged(nameof(SupportsHttp));
                OnPropertyChanged(nameof(ConfigText));
                OnPropertyChanged(nameof(LocationHintText));
                OnPropertyChanged(nameof(IsFullJsonFile));
                OnPropertyChanged(nameof(IsFormFields));
                OnPropertyChanged(nameof(CanOpenConfigDir));
                CopyConfigCmd.RaiseCanExecuteChanged();
                OpenConfigDirCmd.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>当前选中的传输方式（stdio / SSE / HTTP）。</summary>
    public Services.McpTransport SelectedTransport
    {
        get => _selectedTransport;
        set
        {
            if (Set(ref _selectedTransport, value))
            {
                OnPropertyChanged(nameof(IsStdioSelected));
                OnPropertyChanged(nameof(IsSseSelected));
                OnPropertyChanged(nameof(IsHttpSelected));
                OnPropertyChanged(nameof(ConfigText));
                OnPropertyChanged(nameof(LocationHintText));
                OnPropertyChanged(nameof(CanOpenConfigDir));
                OpenConfigDirCmd.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>当前是否选了 stdio（RadioButton 双向绑定用）。</summary>
    public bool IsStdioSelected
    {
        get => _selectedTransport == Services.McpTransport.Stdio;
        set { if (value) SelectedTransport = Services.McpTransport.Stdio; }
    }

    /// <summary>当前是否选了 SSE。</summary>
    public bool IsSseSelected
    {
        get => _selectedTransport == Services.McpTransport.Sse;
        set { if (value) SelectedTransport = Services.McpTransport.Sse; }
    }

    /// <summary>当前是否选了 HTTP。</summary>
    public bool IsHttpSelected
    {
        get => _selectedTransport == Services.McpTransport.Http;
        set { if (value) SelectedTransport = Services.McpTransport.Http; }
    }

    /// <summary>当前客户端是否支持多种传输（决定传输选择器是否显示）。</summary>
    public bool HasMultipleTransports =>
        _selectedClient != null && _selectedClient.SupportedTransports.Count > 1;

    public bool SupportsStdio =>
        _selectedClient?.SupportedTransports.Contains(Services.McpTransport.Stdio) == true;

    public bool SupportsSse =>
        _selectedClient?.SupportedTransports.Contains(Services.McpTransport.Sse) == true;

    public bool SupportsHttp =>
        _selectedClient?.SupportedTransports.Contains(Services.McpTransport.Http) == true;

    /// <summary>当前选中客户端 + 传输方式的配置文本（自动填好真实路径或 URL）。</summary>
    public string ConfigText =>
        _selectedClient != null
            ? Services.AiClientConfigService.GenerateConfig(_selectedClient.Key, _selectedTransport)
            : "";

    /// <summary>当前传输方式下的完整配置位置说明（远程传输自动追加服务器启动提示）。</summary>
    public string LocationHintText
    {
        get
        {
            if (_selectedClient == null) return "";
            var hint = _selectedClient.LocationHint;
            // 远程传输（SSE/HTTP）需要先启动枢途自己的 HTTP/SSE 服务器
            if (_selectedTransport != Services.McpTransport.Stdio)
                hint += "\n\n" + Services.AiClientConfigService.RemoteHint;
            return hint;
        }
    }

    /// <summary>当前客户端是否为"完整 JSON 文件"类型（仅用于配置文本呈现说明）。</summary>
    public bool IsFullJsonFile => _selectedClient?.ConfigKind == Services.AiConfigKind.FullJsonFile;

    /// <summary>当前客户端是否为"表单字段"类型（Qoder，只填 URL）。</summary>
    public bool IsFormFields => _selectedClient?.ConfigKind == Services.AiConfigKind.FormFields;

    /// <summary>
    /// 是否可以"打开配置目录"：仅 Claude/Cursor 且 stdio 模式（远程模式没有本地配置目录可开）。
    /// </summary>
    public bool CanOpenConfigDir =>
        _selectedClient != null
        && _selectedTransport == Services.McpTransport.Stdio
        && (_selectedClient.Key == "claude" || _selectedClient.Key == "cursor");

    /// <summary>MCP exe 是否可用（不存在时在页头提示用户）。</summary>
    public bool IsMcpAvailable => Services.AiClientConfigService.IsMcpAvailable;

    /// <summary>MCP exe 真实路径（显示给用户确认）。</summary>
    public string McpExePath => Services.AiClientConfigService.McpExePath;

    /// <summary>MCP 不可用时的完整警告文字（避免在 XAML 里用 Run 绑定，Run.Text 不是 DP）。</summary>
    public string McpUnavailableHint =>
        "⚠ 未找到 MCP 服务器（" + McpExePath + "）。\n" +
        "请确认枢途已完整安装（Server\\TiaOpennessMcp.exe 应与 TiaOpennessWpf.exe 在同一安装目录）。";

    public RelayCommand CopyConfigCmd { get; }
    public RelayCommand OpenConfigDirCmd { get; }

    private void CopyConfig()
    {
        if (_selectedClient == null) return;
        try
        {
            System.Windows.Clipboard.SetText(ConfigText);
            _main.Notify.Success("配置已复制到剪贴板，粘贴到 " + _selectedClient.Name + " 的配置处即可。", "复制成功");
        }
        catch (System.Exception ex) { _main.Notify.Warning("复制失败: " + MainViewModel.FriendlyExceptionMessage(ex), "复制失败"); }
    }

    /// <summary>打开当前选中客户端的配置文件所在目录（仅 Claude Desktop / Cursor 的 stdio 模式）。</summary>
    private void OpenConfigDir()
    {
        if (_selectedClient == null) return;
        if (!CanOpenConfigDir) return;
        string? dir = _selectedClient.Key switch
        {
            "claude" => System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData) + "\\Claude",
            "cursor" => System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile) + "\\.cursor",
            _ => null,
        };
        if (dir == null) return;
        try
        {
            // 目录不存在则创建（首次配置时 Claude/Cursor 还没生成该文件）
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true });
        }
        catch { /* 忽略 */ }
    }
}
