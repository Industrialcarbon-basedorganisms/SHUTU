using System.IO;
using System.Text.Json;
using Prism.Regions;
using TiaOpennessWpf.Views;

namespace TiaOpennessWpf.ViewModels;

/// <summary>
/// MCP 服务器连接设置（访问地址 / 传输方式 / 是否本机启动）。
/// 持久化到 %LocalAppData%\TiaOpennessWpf\settings.json，修改即保存。
/// </summary>
public sealed class SettingsViewModel : ViewModelBase
{
    /// <summary>全局共享的设置实例（由 Prism 容器在启动时解析并赋值，供 SettingsView 等复用）。</summary>
    public static SettingsViewModel Current { get; set; } = Load();

    private string _serverAddress = "http://127.0.0.1:5180";
    private string _transportMode = "Http";   // "Http" 或 "Stdio"
    private bool _launchLocal = true;
    private bool _showTiaUi;                   // 是否以图形界面模式启动 TIA Portal
    private string _gitRemoteUrl = "";          // Git 远程仓库地址（Gitee/GitHub），用于版本控制推送
    private string _lastProjectRoot = "";        // 上次使用的 TIA 项目根目录，下次打开版本控制页自动恢复
    private int _logRetentionDays = 7;           // 操作日志文件保留天数（过期自动清理），0 表示永久保留

    public string ServerAddress
    {
        get => _serverAddress;
        set { if (Set(ref _serverAddress, value)) Save(); }
    }

    public string TransportMode
    {
        get => _transportMode;
        set { if (Set(ref _transportMode, value)) Save(); }
    }

    public bool LaunchLocal
    {
        get => _launchLocal;
        set { if (Set(ref _launchLocal, value)) Save(); }
    }

    /// <summary>为 true 时，拉起的 MCP 服务器会以 TIA Portal 图形界面模式（WithUserInterface）打开项目。</summary>
    public bool ShowTiaUi
    {
        get => _showTiaUi;
        set { if (Set(ref _showTiaUi, value)) Save(); }
    }

    public bool IsHttp => string.Equals(_transportMode, "Http", System.StringComparison.OrdinalIgnoreCase);

    /// <summary>Git 远程仓库地址（如 https://gitee.com/用户名/仓库.git），用于版本控制推送。</summary>
    public string GitRemoteUrl
    {
        get => _gitRemoteUrl;
        set { if (Set(ref _gitRemoteUrl, value)) Save(); }
    }

    /// <summary>上次使用的 TIA 项目根目录，下次打开版本控制页自动恢复。</summary>
    public string LastProjectRoot
    {
        get => _lastProjectRoot;
        set { if (Set(ref _lastProjectRoot, value)) Save(); }
    }

    /// <summary>操作日志文件保留天数：超过该天数的历史日志文件自动清理；0 表示永久保留。</summary>
    public int LogRetentionDays
    {
        get => _logRetentionDays;
        set
        {
            var v = value < 0 ? 0 : value > 365 ? 365 : value;
            if (Set(ref _logRetentionDays, v)) Save();
        }
    }

    public System.Collections.ObjectModel.ObservableCollection<string> TransportOptions { get; } =
        new() { "Http", "Stdio" };

    /// <summary>“应用并连接”时执行（由视图绑定到 MainViewModel.ReconfigureAndConnectAsync）。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public System.Action? ApplyAction { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public RelayCommand ApplyCmd { get; }

    public SettingsViewModel()
    {
        ApplyCmd = new RelayCommand(() => ApplyAction?.Invoke());
        OpenCertificateCmd = new RelayCommand(() => App.MainVm.ShowDialogWithMask(new BaseDialog("证书与安全", new CertificateSecurityView(), 840, 640)));
    }

    /// <summary>「证书与安全」按钮：以对话框承载证书与安全页。</summary>
    public RelayCommand OpenCertificateCmd { get; }

    /// <summary>导航进入设置页时，将“应用并连接”回调绑定到 MainViewModel。由容器注入共享实例。</summary>
    public void BindApplyAction(MainViewModel main)
    {
        ApplyAction = () => _ = main.ReconfigureAndConnectAsync();
    }

    private static string FilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "TiaOpennessWpf", "settings.json");

    private static SettingsViewModel Load()
    {
        try
        {
            var p = FilePath;
            if (File.Exists(p))
            {
                var json = File.ReadAllText(p);
                var s = JsonSerializer.Deserialize<SettingsViewModel>(json);
                if (s != null) return s;
            }
        }
        catch { /* 忽略损坏的设置，使用默认值 */ }
        return new SettingsViewModel();
    }

    /// <summary>从磁盘重新加载设置到当前实例（容器创建新实例后调用，恢复已保存的值）。</summary>
    public void ReloadFromDisk()
    {
        try
        {
            var p = FilePath;
            if (!File.Exists(p)) return;
            var json = File.ReadAllText(p);
            var loaded = JsonSerializer.Deserialize<SettingsViewModel>(json);
            if (loaded == null) return;
            // 用 Set() 逐字段赋值，确保触发 PropertyChanged 通知 UI
            Set(ref _serverAddress, loaded._serverAddress, nameof(ServerAddress));
            Set(ref _transportMode, loaded._transportMode, nameof(TransportMode));
            Set(ref _launchLocal, loaded._launchLocal, nameof(LaunchLocal));
            Set(ref _showTiaUi, loaded._showTiaUi, nameof(ShowTiaUi));
            Set(ref _gitRemoteUrl, loaded._gitRemoteUrl ?? "", nameof(GitRemoteUrl));
            Set(ref _lastProjectRoot, loaded._lastProjectRoot ?? "", nameof(LastProjectRoot));
            Set(ref _logRetentionDays, loaded._logRetentionDays, nameof(LogRetentionDays));
        }
        catch { /* 忽略损坏的设置 */ }
    }

    public void Save()
    {
        try
        {
            var p = FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllText(p, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* 保存失败不影响使用 */ }
    }
}
