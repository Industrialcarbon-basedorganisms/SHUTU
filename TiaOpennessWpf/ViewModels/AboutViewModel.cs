using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Input;

namespace TiaOpennessWpf.ViewModels;

/// <summary>
/// 「关于」页视图模型：展示品牌、版本、运行时、技术栈、版权与数据目录位置，
/// 提供打开数据/日志目录、复制版本信息、打开项目主页等快捷入口。信息只读，无业务逻辑。
/// </summary>
public sealed class AboutViewModel : ViewModelBase, Prism.Regions.INavigationAware
{
    private readonly MainViewModel _main;

    public AboutViewModel() : this(App.MainVm) { }

    public AboutViewModel(MainViewModel main)
    {
        _main = main;
        OpenAppDataCmd = new RelayCommand(OpenAppData);
        OpenLogsCmd = new RelayCommand(OpenLogs);
        OpenCrashLogCmd = new RelayCommand(OpenCrashLog);
        CopyVersionCmd = new RelayCommand(CopyVersionInfo);
        OpenHomepageCmd = new RelayCommand(OpenHomepage);
        CopyWechatCmd = new RelayCommand(CopyWechat);
        CheckUpdateCmd = new RelayCommand(CheckUpdateAsync, () => !IsCheckingUpdate);

        // 转发 MainVM 的更新状态变更：用户开着"关于"页时，若后台静默检查发现新版本，
        // 版本徽章能立即出现，无需离开再进页面刷新。
        // 直接转发 getter 属性的话，Binding 拿不到变更通知，徽章不会自动显示。
        _main.PropertyChanged += OnMainPropertyChanged;
    }

    private void OnMainPropertyChanged(object? _, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsUpdateAvailable))
            OnPropertyChanged(nameof(IsUpdateAvailable));
        else if (e.PropertyName == nameof(MainViewModel.LatestVersionText))
            OnPropertyChanged(nameof(LatestVersionText));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _main.PropertyChanged -= OnMainPropertyChanged;
        base.Dispose(disposing);
    }

    // ── INavigationAware：作为导航单例复用（IsNavigationTarget=true），
    //    避免每次导航 new 新实例叠加订阅 _main.PropertyChanged 造成累积泄漏。 ──

    public void OnNavigatedTo(Prism.Regions.NavigationContext navigationContext) { }
    public bool IsNavigationTarget(Prism.Regions.NavigationContext navigationContext) => true;
    public void OnNavigatedFrom(Prism.Regions.NavigationContext navigationContext) { }

    private bool _isCheckingUpdate;
    /// <summary>是否正在检查更新（控制按钮可用性，防止重复点击）。</summary>
    public bool IsCheckingUpdate
    {
        get => _isCheckingUpdate;
        private set
        {
            if (Set(ref _isCheckingUpdate, value)) CheckUpdateCmd.RaiseCanExecuteChanged();
        }
    }

    // ── 品牌 ──

    /// <summary>软件名。</summary>
    public string AppName => "枢途";

    /// <summary>标语（一句话定位）。</summary>
    public string Tagline => "TIA Portal 自动化生成台 · 让博途程序搭建又快又稳";

    /// <summary>名字寓意（关于页展示用）。</summary>
    public string NameMeaning =>
        "「枢」指程序生成中枢，「途」暗合博途（TIA Portal）。";

    // ── 联系方式 ──
    /// <summary>联系邮箱（mailto 超链接用）。</summary>
    public string ContactEmail => "zmx371525@outlook.com";
    /// <summary>联系邮箱的 mailto URI。</summary>
    public string ContactEmailUri => "mailto:" + ContactEmail;
    /// <summary>微信号（点击复制到剪贴板）。</summary>
    public string ContactWechat => "z_404_found";

    // ── 版本与运行时 ──

    /// <summary>短版本号（如 "v1.0.0"）。</summary>
    public string ShortVersion
    {
        get
        {
            var ver = Assembly.GetExecutingAssembly().GetName().Version;
            return "v" + (ver?.ToString(3) ?? "1.0.2");
        }
    }

    /// <summary>是否有新版本（透传 MainViewModel 启动静默检查结果，关于页显示红点）。</summary>
    public bool IsUpdateAvailable => _main.IsUpdateAvailable;
    /// <summary>最新版本号文本（如 "v1.0.1"），无更新时为空。</summary>
    public string LatestVersionText => _main.LatestVersionText;

    /// <summary>版本号 + 运行时版本（如 "v1.0.0  ·  .NET 10.0.x"）。</summary>
    public string VersionText => ShortVersion + "  ·  " + RuntimeInformation.FrameworkDescription;

    /// <summary>当前 .NET 运行时与操作系统信息。</summary>
    public string RuntimeText =>
        RuntimeInformation.FrameworkDescription + "  ·  " + RuntimeInformation.OSDescription;

    /// <summary>完整版本信息文本（用于复制到剪贴板，排障时贴给开发者）。</summary>
    public string FullVersionInfo
    {
        get
        {
            var sb = new StringBuilder();
            sb.AppendLine("枢途 版本信息");
            sb.AppendLine("================");
            sb.AppendLine("版本: " + ShortVersion);
            sb.AppendLine("运行时: " + RuntimeInformation.FrameworkDescription);
            sb.AppendLine("操作系统: " + RuntimeInformation.OSDescription);
            sb.AppendLine("进程架构: " + RuntimeInformation.ProcessArchitecture);
            sb.AppendLine("数据目录: " + MainViewModel.AppDataDir);
            sb.AppendLine("MCP 服务器: " + (_main.IsMcpRunning ? "运行中" : "未启动"));
            return sb.ToString();
        }
    }

    // ── 路径 ──

    /// <summary>应用数据目录（设置/日志/崩溃记录都在此）。</summary>
    public string AppDataDir => MainViewModel.AppDataDir;

    // ── 命令 ──
    public RelayCommand OpenAppDataCmd { get; }
    public RelayCommand OpenLogsCmd { get; }
    public RelayCommand OpenCrashLogCmd { get; }
    public RelayCommand CopyVersionCmd { get; }
    public RelayCommand OpenHomepageCmd { get; }
    public RelayCommand CopyWechatCmd { get; }
    public RelayCommand CheckUpdateCmd { get; }

    private void OpenAppData() => OpenExplorer(MainViewModel.AppDataDir);

    private void OpenLogs()
    {
        var logDir = Path.Combine(MainViewModel.AppDataDir, "Logs");
        Directory.CreateDirectory(logDir);
        OpenExplorer(logDir);
    }

    private void OpenCrashLog()
    {
        // crash.log 在数据目录根
        var crashFile = Path.Combine(MainViewModel.AppDataDir, "crash.log");
        if (File.Exists(crashFile))
        {
            // 用记事本打开
            try { Process.Start(new ProcessStartInfo("notepad.exe", crashFile) { UseShellExecute = true }); return; } catch { }
        }
        // 不存在则打开所在目录
        OpenExplorer(MainViewModel.AppDataDir);
    }

    private void CopyVersionInfo()
    {
        try { System.Windows.Clipboard.SetText(FullVersionInfo); _main.Notify.Success("版本信息已复制到剪贴板", "复制成功"); }
        catch (Exception ex) { _main.Notify.Warning("复制失败: " + MainViewModel.FriendlyExceptionMessage(ex), "复制失败"); }
    }

    /// <summary>复制微信号到剪贴板（微信没有跳转协议，点击复制让用户去微信粘贴搜索）。</summary>
    private void CopyWechat()
    {
        try { System.Windows.Clipboard.SetText(ContactWechat); _main.Notify.Success("微信号已复制到剪贴板，可去微信添加朋友", "复制成功"); }
        catch (Exception ex) { _main.Notify.Warning("复制失败: " + MainViewModel.FriendlyExceptionMessage(ex), "复制失败"); }
    }

    private void OpenHomepage()
    {
        try { Process.Start(new ProcessStartInfo("https://gitee.com/zmx371525/shutu") { UseShellExecute = true }); }
        catch { /* 忽略 */ }
    }

    /// <summary>手动检查更新：调 Gitee API，弹窗提示结果。</summary>
    private async void CheckUpdateAsync()
    {
        if (IsCheckingUpdate) return;
        IsCheckingUpdate = true;
        try
        {
            var info = await Services.UpdateService.CheckLatestAsync();
            _main.CachedUpdateInfo = info;
            if (info == null)
            {
                // 查询失败：可能是网络问题或 Gitee 还没发布任何 Release。
                _main.Notify.Warning("检查更新失败：无法连接到 Gitee，或尚未发布任何版本。请检查网络或稍后重试。", "检查失败");
                return;
            }
            if (!info.HasUpdate)
            {
                _main.IsUpdateAvailable = false;
                _main.Notify.Success($"已是最新版本 v{info.CurrentVersion}。", "无需更新");
                return;
            }
            // 有新版本：弹窗显示版本号 + 更新日志，提供"去下载"按钮（半自动，跳转 Gitee）。
            _main.IsUpdateAvailable = true;
            _main.LatestVersionText = "v" + info.LatestVersion;
            // Release body 是 Markdown，先洗成纯文本再上弹窗（否则 ## / ** 等符号直接露出）
            var plain = Services.UpdateService.MarkdownToPlainText(info.ReleaseNotes);
            var notes = string.IsNullOrEmpty(plain)
                ? "（作者未填写更新日志）"
                : (plain.Length > 500 ? plain.Substring(0, 500) + "…" : plain);
            var msg = $"发现新版本：v{info.LatestVersion}（当前 v{info.CurrentVersion}）\n\n"
                      + "更新日志：\n" + notes + "\n\n"
                      + "点击「是」打开 Gitee 下载页面（在浏览器下载 setup.exe 后覆盖安装）。";
            var r = Views.FluentMessageBox.Show(msg, "发现新版本",
                Services.NotifySeverity.Info, Views.FluentMessageBox.Buttons.YesNo);
            if (r == System.Windows.MessageBoxResult.Yes)
            {
                // 仅允许 https://gitee.com 域的链接经 shell 打开，防止远程 API 返回的非常规 scheme 被误执行
                if (System.Uri.TryCreate(info.ReleaseUrl, System.UriKind.Absolute, out var relUri)
                    && relUri.Scheme == System.Uri.UriSchemeHttps
                    && relUri.Host.EndsWith("gitee.com", System.StringComparison.OrdinalIgnoreCase))
                {
                    try { Process.Start(new ProcessStartInfo(info.ReleaseUrl) { UseShellExecute = true }); }
                    catch { /* 忽略 */ }
                }
            }
        }
        catch (Exception ex)
        {
            _main.Notify.Warning("检查更新失败: " + MainViewModel.FriendlyExceptionMessage(ex), "检查失败");
        }
        finally { IsCheckingUpdate = false; }
    }

    private static void OpenExplorer(string path)
    {
        try
        {
            if (!Directory.Exists(path)) Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo("explorer.exe", path) { UseShellExecute = true });
        }
        catch { /* 忽略打开失败 */ }
    }
}
