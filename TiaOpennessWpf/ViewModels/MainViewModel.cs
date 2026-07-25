using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Data;
using MaterialDesignThemes.Wpf;
using Prism.Regions;
using TiaOpennessWpf.Services;
using TiaOpennessWpf.Views;

namespace TiaOpennessWpf.ViewModels;

/// <summary>
/// 应用级主视图模型：持有 MCP 客户端、共享日志与连接状态，供各页面复用。
/// 同时作为 MainWindow 的 DataContext，负责侧边栏区域导航（Prism RequestNavigate）。
/// 客户端根据 SettingsViewModel 的“访问地址 / 传输方式”构建，并可在设置页重新配置。
/// </summary>
public sealed class MainViewModel : ViewModelBase
{
    private readonly IRegionManager _regionManager;
    private TiaMcpClient _client;
    // 保护 _client 的重建/释放与跨线程读，避免与 UI 线程的启停操作并发导致状态损坏。
    private readonly object _clientLock = new();
    private readonly ObservableCollection<string> _log = new();
    // 后台批量日志写入器：AppendLog 把行投递到这里，由单后台线程合并写盘，
    // 避免每次日志都同步 File.AppendAllText 阻塞 UI（响应一次多行时尤其明显）。
    private readonly Services.AsyncFileLogger? _fileLogger;
    private string _connectionStatusText = "未连接 TIA Portal";
    private bool _isConnected;
    private string? _selectedPlc;
    private string _alarmText = string.Empty;
    // 跨页面共享的块名/变量表名列表（供下拉选择，类似 HardwareVm.Devices）。
    // PLC 被选中后自动刷新，各操作页弹窗的 Cbo() 绑定这些列表。
    private readonly ObservableCollection<string> _blockNames = new();
    private readonly ObservableCollection<string> _tagTableNames = new();
    private bool _busy;
    private bool _isMcpRunning;
    private bool _envOk;
    private string _envStatusText = "运行环境未检测";
    private string _envSummary = string.Empty;
    private readonly ObservableCollection<EnvItem> _envItems = new();
    private readonly ObservableCollection<NavItem> _navItems = new();
    private NavItem? _currentNav;

    public MainViewModel(IRegionManager regionManager)
    {
        _regionManager = regionManager;
        _client = BuildClient();
        WireClient(_client);
        Notify = NotificationService.Instance;

        // 初始化后台批量日志写入器（先确保 Logs 目录存在）。
        try
        {
            _fileLogger = new Services.AsyncFileLogger(LogDirectory, "operation_");
        }
        catch { /* 目录创建失败则退化为不落盘，仅保留内存日志 */ }

        // 将"应用并连接"回调绑定到全局设置单例（SettingsView 现直接绑定此单例，确保 UI 改动生效）。
        SettingsViewModel.Current.BindApplyAction(this);

        // 应用退出时释放 MCP 客户端与日志写入器，杀掉子进程避免后台残留。
        // 先隐藏窗口避免冻结感，在后台线程执行 Dispose（含优雅关闭子进程），设总超时 5 秒兼顾响应与清理。
        Application.Current.Exit += (_, _) =>
        {
            try { Application.Current.MainWindow?.Hide(); } catch { }
            var client = _client;
            var logger = _fileLogger;
            var cleanupDone = new ManualResetEventSlim(false);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { client.Dispose(); } catch { }
                try { logger?.Dispose(); } catch { }
                cleanupDone.Set();
            });
            cleanupDone.Wait(TimeSpan.FromSeconds(5));
        };

        // 启动静默检查更新（后台 fire-and-forget，不阻塞启动；失败不打扰用户）。
        // 延迟 3 秒再查，避免与启动期 MCP 连接、日志初始化抢网络/IO。
        _ = CheckForUpdateAfterDelayAsync();

        ToggleMcpCmd = new RelayCommand(ToggleMcpAsync);
        ApplyUrlCmd = new RelayCommand(ApplyUrlAsync);
        OpenLogCmd = new RelayCommand(OpenLog);
        RefreshEnvCmd = new RelayCommand(RefreshEnv);
        RepairEnvCmd = new RelayCommand(RepairEnvironment, CanRepair);
        NavigateCmd = new RelayCommand<NavItem?>(Navigate);
        OpenOpDialogCmd = new RelayCommand<string>(OpenOpDialog);
        ClearAlarmCmd = new RelayCommand(ClearAlarm);

        // IconKind = MD PackIcon 矢量图标（内嵌路径数据，不依赖系统字体）。

        // ── 程序开发（变量 / 数据类型 / 块 / 代码生成）──
        _navItems.Add(new NavItem { Title = "变量表", View = "TagManagementView", IconKind = PackIconKind.TagOutline, Group = "程序开发" });
        _navItems.Add(new NavItem { Title = "PLC 数据类型", View = "UdtView", IconKind = PackIconKind.CodeTags, Group = "程序开发" });
        _navItems.Add(new NavItem { Title = "程序块管理", View = "BlocksView", IconKind = PackIconKind.CubeOutline, Group = "程序开发" });
        _navItems.Add(new NavItem { Title = "程序生成", View = "GeneratorView", IconKind = PackIconKind.AutoFix, Group = "程序开发" });

        // ── 项目与设备（版本控制 / 模板 / 跨项目同步）──
        _navItems.Add(new NavItem { Title = "版本控制", View = "VersionControlView", IconKind = PackIconKind.SourceBranch, Group = "项目与设备" });
        _navItems.Add(new NavItem { Title = "设备模板", View = "DeviceTemplateView", IconKind = PackIconKind.CubeOutline, Group = "项目与设备" });
        _navItems.Add(new NavItem { Title = "跨项目同步", View = "ProjectSyncView", IconKind = PackIconKind.SwapHorizontal, Group = "项目与设备" });

        // ── 审计与文档（质量 / 导出）──
        _navItems.Add(new NavItem { Title = "项目审计", View = "AuditView", IconKind = PackIconKind.EyeOutline, Group = "审计与文档" });
        _navItems.Add(new NavItem { Title = "文档导出", View = "DocExportView", IconKind = PackIconKind.FileExportOutline, Group = "审计与文档" });

        // ── 系统 ──
        _navItems.Add(new NavItem { Title = "设置", View = "SettingsView", IconKind = PackIconKind.Cog, Group = "系统" });
        _navItems.Add(new NavItem { Title = "AI 客户端配置", View = "AiSetupView", IconKind = PackIconKind.Web, Group = "系统" });
        _navItems.Add(new NavItem { Title = "运行日志", View = "LogView", IconKind = PackIconKind.FileDocumentOutline, Group = "系统" });
        _navItems.Add(new NavItem { Title = "关于", View = "AboutView", IconKind = PackIconKind.InformationOutline, Group = "系统" });

        // 高级功能（工艺对象 / HMI 管理 / 库与主副本 / 协作与集成）已合并为 AdvancedHubView 卡片入口。
        // 以下二级页面已改为父页面内的按钮呼出（BaseDialog 承载），不再注册为导航条目。

        // 启动后异步加载近 N 天的操作日志历史（避免在构造期同步读磁盘延迟窗口显示）
        Application.Current.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,
            new Action(LoadOperationLogHistory));

        RefreshEnv();
    }

    /// <summary>侧边栏导航菜单原始集合。</summary>
    public ObservableCollection<NavItem> NavItems => _navItems;

    /// <summary>带分组的侧边栏视图，供 MainWindow ListBox 的 ItemsSource 绑定。</summary>
    public ListCollectionView NavItemsView
    {
        get
        {
            var view = (ListCollectionView)CollectionViewSource.GetDefaultView(_navItems);
            if (view.GroupDescriptions.Count == 0)
                view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(NavItem.Group)));
            return view;
        }
    }

    /// <summary>当前选中的导航项；变更时驱动区域导航切换页面。</summary>
    public NavItem? CurrentNav
    {
        get => _currentNav;
        set
        {
            if (!Set(ref _currentNav, value)) return;
            if (value != null)
            {
                _regionManager.RequestNavigate("MainRegion", value.View);
            }
        }
    }

    /// <summary>侧边栏条目点击命令（以导航项为目标）。</summary>
    public RelayCommand<NavItem?> NavigateCmd { get; }

    private void Navigate(NavItem? item)
    {
        if (item != null)
            CurrentNav = item;
    }

    /// <summary>通用操作栏：打开对应操作的弹窗（连接/项目、硬件配置、编译/保存、下载与在线），避免切换整页。操作完关掉弹窗即回到原页面。</summary>
    public RelayCommand<string> OpenOpDialogCmd { get; }

    private void OpenOpDialog(string? view)
    {
        if (string.IsNullOrEmpty(view)) return;
        FrameworkElement child = view switch
        {
            "ConnectionView" => new Views.ConnectionView(),
            "HardwareView" => new Views.HardwareView(),
            "BuildView" => new Views.BuildView(),
            "OnlineView" => new Views.OnlineView(),
            _ => null!
        };
        if (child == null) return;

        // 弹窗打开时自动刷新所需数据（这些页面原本靠导航进入才刷新，宿主到弹窗后需主动触发）。
        child.Loaded += (_, _) =>
        {
            switch (view)
            {
                case "ConnectionView":
                    // 已连接时后台静默刷新项目信息（不转圈）；未连接则不刷新，显示默认提示，等用户主动操作。
                    if (child is Views.ConnectionView cv && cv.DataContext is ConnectionViewModel cvm && IsConnected)
                        RefreshInfoSafe(cvm);
                    break;
                case "HardwareView":
                    // 已连接时后台静默刷新设备列表（RefreshDevicesAsync 不切忙态，不转圈）；未连接则不刷新，等用户主动操作。
                    if (child is Views.HardwareView hv && hv.DataContext is HardwareViewModel hvm && IsConnected)
                        RefreshDevicesSafe(hvm);
                    break;
            }
        };

        var (title, w, h) = view switch
        {
            "ConnectionView" => ("连接 / 项目", 900, 660),
            "HardwareView" => ("硬件配置", 900, 640),
            "BuildView" => ("编译 / 保存", 860, 600),
            "OnlineView" => ("下载与在线", 900, 640),
            _ => ("操作", 860, 600)
        };
        ShowDialogWithMask(new Views.BaseDialog(title, child, w, h));
    }

    public TiaMcpClient Client => _client;
    public ObservableCollection<string> Log => _log;

    /// <summary>统一通知服务（Toast/InfoBar）。各页面 VM 通过 _main.Notify 调用。</summary>
    public INotificationService Notify { get; }

    /// <summary>全局共享的硬件配置视图模型（单例），承载项目设备列表。</summary>
    public HardwareViewModel HardwareVm { get; set; } = null!;

    /// <summary>供状态栏 MCP 弹窗直接绑定“访问地址 / 传输方式”等设置。</summary>
    public SettingsViewModel Settings => SettingsViewModel.Current;

    /// <summary>MCP 服务器是否已启动（供状态栏右侧指示与弹窗启停使用）。</summary>
    public bool IsMcpRunning
    {
        get => _isMcpRunning;
        set
        {
            if (Set(ref _isMcpRunning, value))
            {
                OnPropertyChanged(nameof(McpStatusText));
            }
        }
    }

    public string McpStatusText => _isMcpRunning ? "MCP 服务已启动" : "MCP 服务未启动";

    /// <summary>运行环境是否满足要求（Openness API + 本地用户组）。</summary>
    public bool EnvOk
    {
        get => _envOk;
        set => Set(ref _envOk, value);
    }

    public string EnvStatusText
    {
        get => _envStatusText;
        set => Set(ref _envStatusText, value);
    }

    /// <summary>环境检测明细项（供状态栏弹窗展示）。</summary>
    public ObservableCollection<EnvItem> EnvironmentItems => _envItems;

    /// <summary>环境检测结论摘要（供状态栏弹窗展示）。</summary>
    public string EnvSummary
    {
        get => _envSummary;
        set => Set(ref _envSummary, value);
    }

    public RelayCommand ToggleMcpCmd { get; }
    public RelayCommand ApplyUrlCmd { get; }
    public RelayCommand OpenLogCmd { get; }
    public RelayCommand RefreshEnvCmd { get; }
    public RelayCommand RepairEnvCmd { get; }

    /// <summary>状态栏「运行日志」：导航到运行日志页面（独立导航页，不再弹窗）。</summary>
    private void OpenLog()
    {
        var item = _navItems.FirstOrDefault(n => n.View == "LogView");
        if (item != null)
            CurrentNav = item;
    }

    public bool IsConnected
    {
        get => _isConnected;
        set => Set(ref _isConnected, value);
    }

    public string? SelectedPlc
    {
        get => _selectedPlc;
        set
        {
            if (!Set(ref _selectedPlc, value)) return;
            OnPropertyChanged(nameof(SelectedPlcText));
            // 选中 PLC 后异步刷新块名/变量表名列表，供各操作页下拉使用。
            RefreshBlockAndTagNamesSafe();
        }
    }

    /// <summary>底部状态栏显示的 TIA 连接状态文字（仅连接状态，不含操作异常）。</summary>
    public string ConnectionStatusText
    {
        get => _connectionStatusText;
        set => Set(ref _connectionStatusText, value);
    }

    /// <summary>顶部操作栏显示的当前选中 PLC 名称；未选中时提示“未选择 PLC”。</summary>
    public string SelectedPlcText => string.IsNullOrEmpty(_selectedPlc) ? "未选择 PLC" : _selectedPlc;

    /// <summary>操作异常报警文字；为空表示无异常。由 RunAsync 在出错时写入。</summary>
    public string AlarmText
    {
        get => _alarmText;
        set
        {
            if (Set(ref _alarmText, value))
                OnPropertyChanged(nameof(HasAlarm));
        }
    }

    /// <summary>是否存在未清除的操作异常（控制状态栏报警区可见性）。</summary>
    public bool HasAlarm => !string.IsNullOrEmpty(_alarmText);

    // ── 在线更新检查 ──
    // 启动时静默查询 Gitee 最新 Release；有新版时置位，状态栏/关于页据此提示（不弹窗打扰）。
    private bool _isUpdateAvailable;
    /// <summary>是否有新版本（启动静默检查结果）。</summary>
    public bool IsUpdateAvailable
    {
        get => _isUpdateAvailable;
        internal set => Set(ref _isUpdateAvailable, value);
    }

    private string _latestVersionText = "";
    /// <summary>最新版本号文本（如 "v1.0.1"），无更新时为空。</summary>
    public string LatestVersionText
    {
        get => _latestVersionText;
        internal set => Set(ref _latestVersionText, value);
    }

    /// <summary>最近一次检查到的更新信息（供关于页"手动检查"复用，避免重复请求）。</summary>
    public Services.UpdateInfo? CachedUpdateInfo { get; internal set; }

    /// <summary>延迟 3 秒后静默检查更新（避免与启动期抢网络/IO）。独立 async 方法比 ContinueWith 更清晰。</summary>
    private async Task CheckForUpdateAfterDelayAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(3));
            await CheckForUpdateSilentlyAsync();
        }
        catch { /* 静默模式，绝不影响主流程 */ }
    }

    /// <summary>启动时静默检查更新（失败/无更新都不打扰用户）。</summary>
    public async Task CheckForUpdateSilentlyAsync()
    {
        try
        {
            var info = await Services.UpdateService.CheckLatestAsync();
            CachedUpdateInfo = info;
            if (info != null && info.HasUpdate)
            {
                IsUpdateAvailable = true;
                LatestVersionText = "v" + info.LatestVersion.ToString();
                AppendLog("发现新版本: v" + info.LatestVersion + "（当前 v" + info.CurrentVersion + "），可在「关于」页下载。");
            }
            else
            {
                IsUpdateAvailable = false;
                LatestVersionText = "";
            }
        }
        catch
        {
            // 静默检查绝不能因网络问题打扰用户，失败就当作"未知"。
            IsUpdateAvailable = false;
        }
    }

    /// <summary>清除状态栏操作异常报警。</summary>
    public RelayCommand ClearAlarmCmd { get; }

    private void ClearAlarm() => AlarmText = string.Empty;

    /// <summary>当前 PLC 软件下的块名列表（跨页面共享，供下拉选择）。</summary>
    public ObservableCollection<string> BlockNames => _blockNames;

    /// <summary>当前 PLC 软件下的变量表名列表（跨页面共享，供下拉选择）。</summary>
    public ObservableCollection<string> TagTableNames => _tagTableNames;

    /// <summary>刷新块名与变量表名列表（PLC 选中后自动调用，也可手动触发）。</summary>
    private bool _refreshingNames;
    public async Task RefreshBlockAndTagNamesAsync()
    {
        if (!IsMcpRunning || string.IsNullOrEmpty(_selectedPlc)) return;
        if (_refreshingNames) return; // 防并发重入导致两个集合同时被清空/填充
        _refreshingNames = true;
        try
        {
            await RefreshListAsync("tia_list_blocks", _blockNames);
            await RefreshListAsync("tia_list_tag_tables", _tagTableNames);
        }
        finally { _refreshingNames = false; }
    }

    /// <summary>调用一个「仅返回对象名清单」的工具，按行解析填充到目标集合。</summary>
    private async Task RefreshListAsync(string tool, ObservableCollection<string> target)
    {
        try
        {
            var client = _client;
            var (text, isError) = await client.CallToolAsync(tool, new());
            IsMcpRunning = client.IsStarted;
            if (isError) return;
            // list_blocks / list_tag_tables 的输出形如 "- FB_Motor [FB] (SCL)" / "- TagTable_1"，
            // 取每行首列（首个空白或方括号前的单词）作为可选项。
            var names = new List<string>();
            foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
            {
                var line = raw.TrimStart(' ', '-', '•');
                if (string.IsNullOrWhiteSpace(line)) continue;
                // 截断到首个空白或 '[' 之前，得到纯名称。
                int cut = line.Length;
                int sp = line.IndexOf(' ');
                int br = line.IndexOf('[');
                if (sp >= 0 && sp < cut) cut = sp;
                if (br >= 0 && br < cut) cut = br;
                var name = line.Substring(0, cut).Trim();
                if (!string.IsNullOrEmpty(name)) names.Add(name);
            }
            // Fix #5: 使用 UI 线程操作 ObservableCollection，避免跨线程异常
            System.Windows.Application.Current?.Dispatcher.Invoke(() =>
            {
                target.Clear();
                foreach (var n in names) target.Add(n);
            });
        }
        catch { /* 列表刷新失败不阻断主流程 */ }
    }

    // Fix #5: 安全的 fire-and-forget 包装方法，在线程池中静默执行并在 UI 线程上报错

    private static async void RefreshInfoSafe(ConnectionViewModel cvm)
    {
        try { await cvm.RefreshInfoSilentlyAsync().ConfigureAwait(false); }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine($"[MainVM] RefreshInfo failed: {ex.Message}"); }
    }

    private static async void RefreshDevicesSafe(HardwareViewModel hvm)
    {
        try { await hvm.RefreshDevicesAsync().ConfigureAwait(false); }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine($"[MainVM] RefreshDevices failed: {ex.Message}"); }
    }

    private async void RefreshBlockAndTagNamesSafe()
    {
        try { await RefreshBlockAndTagNamesAsync().ConfigureAwait(false); }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine($"[MainVM] RefreshBlockAndTagNames failed: {ex.Message}"); }
    }

    public bool IsBusy
    {
        get => _busy;
        set
        {
            if (!Set(ref _busy, value)) return;
            // 忙碌遮罩显示已耗时秒数：让用户感知长操作还在活着，而非界面卡死
            if (value)
            {
                _busyStart = DateTime.UtcNow;
                BusyElapsedText = "已耗时 0 秒";
                _busyTimer ??= CreateBusyTimer();
                _busyTimer.Start();
            }
            else
            {
                _busyTimer?.Stop();
                BusyElapsedText = string.Empty;
            }
        }
    }

    private System.Windows.Threading.DispatcherTimer? _busyTimer;
    private DateTime _busyStart;
    private string _busyElapsedText = string.Empty;

    /// <summary>忙碌遮罩上的已耗时文本（每秒刷新，如「已耗时 12 秒」）。</summary>
    public string BusyElapsedText
    {
        get => _busyElapsedText;
        set => Set(ref _busyElapsedText, value);
    }

    private System.Windows.Threading.DispatcherTimer CreateBusyTimer()
    {
        var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        t.Tick += (_, _) => BusyElapsedText = $"已耗时 {(int)(DateTime.UtcNow - _busyStart).TotalSeconds} 秒";
        return t;
    }

    private bool _isDialogOpen;
    /// <summary>是否有自定义弹窗（BaseDialog/OperationDialog/AddPlcWindow）打开。
    /// 绑定到 MainWindow 的半透明遮罩层，弹窗打开时遮罩主窗口。</summary>
    public bool IsDialogOpen
    {
        get => _isDialogOpen;
        set => Set(ref _isDialogOpen, value);
    }

    /// <summary>打开一个模态弹窗并自动控制遮罩层（打开前显示遮罩，关闭后移除）。</summary>
    public void ShowDialogWithMask(System.Windows.Window dialog)
    {
        IsDialogOpen = true;
        try
        {
            // 确保设置 Owner（调用方可能未设置），使模态对话框自然保持在所有者之上。
            // 不使用 Topmost=true，避免弹窗遮挡其他软件窗口。
            dialog.Owner ??= Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
                            ?? Application.Current?.MainWindow;
            dialog.ShowDialog();
        }
        finally { IsDialogOpen = false; }
    }

    private static TiaMcpClient BuildClient()
    {
        var s = SettingsViewModel.Current;
        var exe = Path.Combine(AppContext.BaseDirectory, "Server", "TiaOpennessMcp.exe");
        return s.IsHttp
            ? new TiaMcpClient(s.ServerAddress, McpTransport.Http, exe, s.LaunchLocal, s.ShowTiaUi)
            : new TiaMcpClient(s.ServerAddress, McpTransport.Stdio, exe, s.LaunchLocal, s.ShowTiaUi);
    }

    /// <summary>为新的 _client 订阅服务器崩溃事件，崩溃时刷新状态并提示用户。
    /// 在每次重建 _client 后调用（构造、Reconfigure、ApplyUrl）。</summary>
    private void WireClient(TiaMcpClient client)
    {
        // 先退订再订阅，避免多次重建客户端时叠加匿名 lambda（旧 client 已 Dispose，防止悬挂回调）。
        client.ServerExited -= OnServerExited;
        client.ServerExited += OnServerExited;
    }

    private void OnServerExited(int? code)
    {
        // 回调来自 ThreadPool 线程（Process.Exited），切回 UI 线程更新状态。
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            IsMcpRunning = false;
            AlarmText = "MCP 服务器意外退出";
            AppendLog("! MCP 服务器进程已退出（退出码 " + (code?.ToString() ?? "未知") + "）。请重新启动服务。");
            Notify.Error("MCP 服务器进程意外退出（退出码 " + (code?.ToString() ?? "未知") + "）。请点击右下角状态栏重新启动服务。", "MCP 服务器已停止");
        });
    }

    /// <summary>根据当前设置重新构建并启动客户端（设置页“应用并连接”时调用）。</summary>
    public async Task ReconfigureAndConnectAsync()
    {
            // 版本切换/重连前，先请求旧服务器优雅退出：让它关闭自己经 Openness 启动的 TIA Portal 实例，
            // 避免直接强杀导致 TIA Portal 变孤儿累积（反复切版本会引发 “Connection to TiaPortal failed”）。
            // 异步等待，不冻结 UI；随后的 Dispose 对已退出的进程会瞬间返回。
            TiaMcpClient old;
            lock (_clientLock) { old = _client; }
            try { await old.ShutdownServerGracefullyAsync(); } catch { }
    
            // 并行：释放旧客户端 + 预构建新客户端（纯内存操作），同时等待旧 TIA Portal 进程退出。
            TiaMcpClient newClient;
            lock (_clientLock)
            {
                try { _client.Dispose(); } catch { }
                newClient = BuildClient();
                _client = newClient;
            }
    
            // 关键：旧 MCP 经 _portal.Dispose() 退出后，TIA Portal 进程可能仍在退出过程中
            // （COM 异步释放，Dispose 返回不等于进程已退出）。此处确保残留 TIA Portal 进程退出后再启动新 MCP。
            await EnsureOldTiaPortalExitedAsync();
    
            WireClient(newClient);
            await EnsureStartedAsync();
        IsMcpRunning = _client.IsStarted;
    }
    
    /// <summary>等待旧 MCP 经 _portal.Dispose() 触发的 TIA Portal 实例退出（版本切换时调用）。
    /// 异步轮询，不阻塞 UI 线程。只等不杀：检测实例数减少即可认定我们管理的那个已退出；
    /// 超时后不强制 Kill，避免误关用户手动打开的其它版本项目。</summary>
    private async Task EnsureOldTiaPortalExitedAsync()
    {
        try
        {
            int initialCount = Process.GetProcessesByName("Siemens.Automation.Portal").Length;
            if (initialCount == 0) return;
    
            Notify.Info("正在等待旧版 TIA Portal 退出…");
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 10_000)
            {
                var currentCount = Process.GetProcessesByName("Siemens.Automation.Portal").Length;
                if (currentCount < initialCount || currentCount == 0)
                    return;
                await Task.Delay(500);
            }
            // 超时后实例数未减少 → 残留实例可能全为用户手动打开的；不强制 Kill。
        }
        catch { /* 尽力而为，失败不阻断后续启动 */ }
    }

    /// <summary>确保 MCP 服务器已启动并完成握手。</summary>
    public Task EnsureStartedAsync() => _client.StartAsync();

    // ---------------------------------------------------------------------
    // 运行环境检测（状态栏左侧）
    // ---------------------------------------------------------------------

    /// <summary>检测 Openness 运行环境，刷新状态栏左侧的“运行环境”指示与弹窗明细。</summary>
    public void RefreshEnv()
    {
        try
        {
            var items = EnvironmentService.Check();
            _envItems.Clear();
            foreach (var it in items)
                _envItems.Add(it);
            int bad = items.Count(i => !i.Ok);
            EnvOk = bad == 0;
            EnvStatusText = bad == 0 ? "运行环境正常" : bad + " 项环境未通过";
            EnvSummary = bad == 0
                ? "运行环境满足要求，可正常连接 Openness。"
                : bad + " 项环境检查未通过，请点击“修复用户组”或将当前用户加入 Openness 本地组。";
        }
        catch (Exception ex)
        {
            EnvOk = false;
            EnvStatusText = "环境检测失败";
            EnvSummary = ex.Message;
        }
    }

    private void RepairEnvironment()
    {
        string msg = EnvironmentService.RepairUserGroup();
        AppendLog("[环境修复] " + msg);
        RefreshEnv();
    }

    private bool CanRepair() => true;

    // ---------------------------------------------------------------------
    // MCP 服务器启停（状态栏右侧弹窗）
    // ---------------------------------------------------------------------

    /// <summary>启动 / 停止 MCP 服务器（弹窗按钮）。停止即释放客户端并终止本机服务进程。</summary>
    private async Task ToggleMcpAsync()
    {
        if (IsMcpRunning)
        {
            IsMcpRunning = false;
            AppendLog("[MCP] 正在停止服务…");
            await Task.Run(() =>
            {
                lock (_clientLock)
                {
                    try { _client.Dispose(); } catch { }
                    _client = BuildClient();
                }
            });
            WireClient(_client);
            AppendLog("[MCP] 服务已停止");
        }
        else
        {
            try
            {
                await EnsureStartedAsync();
                IsMcpRunning = _client.IsStarted;
                AppendLog("[MCP] 服务已启动: " + Settings.ServerAddress);
            }
            catch (Exception ex)
            {
                IsMcpRunning = false;
                AppendLog("[MCP] 启动失败: " + ex.Message);
            }
        }
    }

    /// <summary>应用弹窗里修改后的地址：仅保存设置并重建客户端，不自动启动服务。
    /// 启动由右下角状态栏的“启动 / 停止”按钮控制。</summary>
    private async Task ApplyUrlAsync()
    {
        Settings.Save();
            lock (_clientLock)
            {
                try { _client.Dispose(); } catch { }
                _client = BuildClient();
            }
            WireClient(_client);
            IsMcpRunning = false;
            AppendLog("[MCP] 已应用地址（未启动）: " + Settings.ServerAddress);
        await Task.CompletedTask;
    }

    /// <summary>调用一个 MCP 工具，并把请求/响应写入共享日志。
    /// 若服务未启动，提示用户先在右下角状态栏启动。
    /// <param name="showBusy">是否触发全局「加载中」遮罩（绑定 MainViewModel.IsBusy）。
    /// 列表刷新等轻量后台操作应传 false，避免在进入页面等场景误弹全屏遮罩；
    /// 真正的导出/耗时操作用默认 true。</param></summary>
    public async Task<(string text, bool isError)> RunAsync(string tool, Dictionary<string, object?> args, string? label = null, bool showBusy = true)
    {
        if (!IsMcpRunning)
        {
            AppendLog(">> " + (label ?? tool));
            AppendLog("   ! MCP 服务未启动，请先在右下角状态栏点击启动。");
            // 用非阻塞 Toast 替代原生 MessageBox：引导用户看右下角状态栏启动服务
            Notify.Warning("MCP 服务未启动，无法执行「" + (label ?? tool) + "」。请点击右下角状态栏的 MCP 区域启动服务。");
            return ("MCP 服务未启动", true);
        }

        if (showBusy) IsBusy = true;
        var client = _client;
        try
        {
            AppendLog(">> " + (label ?? tool));
            var callTask = client.CallToolAsync(tool, args);
            // 前台操作加「未响应」判定：超过阈值仍无响应就弹「继续等待 / 停止等待」，
            // 类似 Windows 程序未响应对话框。后台刷新（showBusy=false）不弹窗打扰。
            // 首次 30 秒提问，选继续后每 60 秒再问，避免大项目编译/下载等正常长操作频繁打断。
            if (showBusy)
            {
                var wait = TimeSpan.FromSeconds(30);
                var waited = TimeSpan.Zero;
                while (await Task.WhenAny(callTask, Task.Delay(wait)) != callTask)
                {
                    waited += wait;
                    var keep = FluentMessageBox.Show(
                        "「" + (label ?? tool) + "」已等待 " + (int)waited.TotalSeconds + " 秒，TIA Portal 仍未响应。\n\n" +
                        "大型项目的编译、下载、归档等操作可能需要更长时间；若确认已卡死可停止等待。\n" +
                        "（停止等待仅放弃本次结果，TIA Portal 内部可能仍在执行该操作）",
                        "操作响应缓慢",
                        NotifySeverity.Warning,
                        FluentMessageBox.Buttons.YesNo,
                        primaryText: "继续等待",
                        secondaryText: "停止等待") == MessageBoxResult.Yes;
                    if (!keep)
                    {
                        ObserveAbandonedCall(callTask, label ?? tool);
                        AppendLog("   ! 用户停止等待，已放弃本次操作结果。");
                        AlarmText = "已停止等待「" + (label ?? tool) + "」";
                        return ("已停止等待，操作结果被放弃（TIA Portal 可能仍在后台执行）", true);
                    }
                    wait = TimeSpan.FromSeconds(60);
                }
            }
            var (text, isError) = await callTask;
            IsMcpRunning = client.IsStarted;
            foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
                AppendLog("   " + line);
            if (isError)
                AlarmText = "操作失败，请查看日志";
            else
                AlarmText = string.Empty;
            return (text, isError);
        }
        catch (Exception ex)
        {
            AlarmText = "操作异常，请查看日志";
            // 用户日志只显示友好提示，不暴露英文堆栈/技术细节；
            // 完整异常写入崩溃日志便于排查。
            var friendly = FriendlyExceptionMessage(ex);
            AppendLog("   ! 操作失败: " + friendly);
            WriteCrashLog($"RunAsync({tool}) 异常\n{ex}\n\n");
            // 若异常指向 TIA 会话失效（项目被关闭/连接断开），同步刷新 IsConnected，
            // 避免状态栏仍显示"已连接"而后续操作继续在断开会话上失败。
            if (IndicatesSessionLost(ex))
            {
                SetConnected(false, "TIA 项目连接已断开");
                IsMcpRunning = client.IsStarted;
            }
            return (friendly, true);
        }
        finally
        {
            if (showBusy) IsBusy = false;
        }
    }

    /// <summary>观察被用户放弃的调用：避免未观察任务异常，并在其最终返回时补记一条日志，
    /// 让用户知道后台操作实际上完成了（结果已丢弃）。</summary>
    private void ObserveAbandonedCall(Task<(string text, bool isError)> callTask, string opName)
    {
        _ = callTask.ContinueWith(t =>
        {
            if (t.IsFaulted)
            {
                WriteCrashLog($"被放弃的调用「{opName}」最终失败\n{t.Exception}\n\n");
            }
            else
            {
                Application.Current?.Dispatcher.BeginInvoke(() =>
                    AppendLog($"   （迟到响应）「{opName}」已在后台完成，结果已丢弃。"));
            }
        }, TaskScheduler.Default);
    }

    /// <summary>
    /// 把底层抛出的英文/技术异常转换为对最终用户友好的中文提示。
    /// 常见模式：通信失败、超时、TIA 会话失效等。无法识别时返回"操作失败 + 简短原因"。
    /// 调用方应优先使用本方法的结果展示给用户，原始异常写到崩溃日志。
    /// </summary>
    public static string FriendlyExceptionMessage(Exception ex)
    {
        if (ex == null) return "操作失败。";
        var msg = ex.Message ?? "";
        // 超时
        if (ex is TimeoutException || msg.IndexOf("超时", StringComparison.Ordinal) >= 0 || msg.IndexOf("timeout", StringComparison.OrdinalIgnoreCase) >= 0)
            return "操作超时（TIA Portal 响应过慢或未响应）。请稍后重试，或重启 TIA Portal 后再连接。";
        // 通信/连接
        if (msg.IndexOf("connection", StringComparison.OrdinalIgnoreCase) >= 0
            || msg.IndexOf("refused", StringComparison.OrdinalIgnoreCase) >= 0
            || msg.IndexOf("SSE endpoint", StringComparison.OrdinalIgnoreCase) >= 0)
            return "无法连接 MCP 服务器。请确认右下角状态栏 MCP 服务已启动，或重新启动它。";
        // TIA 会话脏污（第三波安全加固引入的提示）
        if (msg.IndexOf("脏污", StringComparison.Ordinal) >= 0)
            return msg; // 该提示本身已是友好的中文
        // Openness 常见：值不在预期范围
        if (msg.IndexOf("Value does not fall within the expected range", StringComparison.OrdinalIgnoreCase) >= 0)
            return "TIA Portal 拒绝了操作（参数值不在预期范围）。请检查输入是否完整正确，或项目状态是否支持此操作。";
        // 兜底：给出简短原因（截断过长的英文）
        var brief = msg.Length > 120 ? msg.Substring(0, 120) + "…" : msg;
        return "操作失败: " + brief;
    }

    /// <summary>判断异常是否表明 TIA 会话已失效（项目被关闭/连接断开/对象已释放），
    /// 以便同步刷新 IsConnected 状态，避免状态栏误导。</summary>
    private static bool IndicatesSessionLost(Exception ex)
    {
        var msg = (ex?.Message ?? "") + " " + (ex?.GetType().Name ?? "");
        if (msg.IndexOf("disposed", StringComparison.OrdinalIgnoreCase) >= 0) return true;
        if (msg.IndexOf("EngineeringObjectDisposed", StringComparison.OrdinalIgnoreCase) >= 0) return true;
        if (msg.IndexOf("no project", StringComparison.OrdinalIgnoreCase) >= 0) return true;
        if (msg.IndexOf("项目", StringComparison.Ordinal) >= 0
            && msg.IndexOf("未打开", StringComparison.Ordinal) >= 0) return true;
        if (msg.IndexOf("会话", StringComparison.Ordinal) >= 0
            && (msg.IndexOf("脏污", StringComparison.Ordinal) >= 0 || msg.IndexOf("失效", StringComparison.Ordinal) >= 0)) return true;
        return false;
    }

    /// <summary>把异常/诊断信息写入崩溃日志（位于 %LOCALAPPDATA%，便于排障且不暴露给用户）。
    /// 超 1MB 自动滚动归档为 crash.{时间戳}.log，避免长期累积导致 notepad 打开卡死。
    /// 历史归档保留最近 5 份，超出自动删除最旧的。</summary>
    public static void WriteCrashLog(string content)
    {
        try
        {
            var dir = AppDataDir;
            Directory.CreateDirectory(dir);
            var crashLogPath = System.IO.Path.Combine(dir, "crash.log");
            // 大小检查：超 1MB 归档（用 FileInfo 避免读取整个文件）
            try
            {
                var fi = new FileInfo(crashLogPath);
                if (fi.Exists && fi.Length > 1024 * 1024)
                {
                    var archiveName = "crash." + DateTime.Now.ToString("yyyyMMdd_HHmmss", System.Globalization.CultureInfo.InvariantCulture) + ".log";
                    fi.MoveTo(System.IO.Path.Combine(dir, archiveName));
                    // 清理旧归档：按修改时间倒序，保留最近 5 份
                    var archives = Directory.GetFiles(dir, "crash.*.log")
                        .Select(p => new FileInfo(p))
                        .OrderByDescending(f => f.LastWriteTime)
                        .Skip(5)
                        .ToList();
                    foreach (var old in archives)
                    {
                        try { old.Delete(); } catch { /* 删旧归档失败不影响写入 */ }
                    }
                }
            }
            catch { /* 归档失败不影响主写入路径 */ }
            System.IO.File.AppendAllText(
                crashLogPath,
                $"[{DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture)}] {content}");
        }
        catch { /* 写日志失败不能影响主流程 */ }
    }

    /// <summary>应用数据目录（%LOCALAPPDATA%\TiaOpennessWpf），存放设置/日志/崩溃记录。</summary>
    public static string AppDataDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TiaOpennessWpf");

    /// <summary>操作日志按日期落盘的目录（%LOCALAPPDATA%\TiaOpennessWpf\Logs），
    /// 历史日志按天分文件，便于按保留天数清理。用 LOCALAPPDATA 而非 exe 目录，
    /// 避免应用装到 Program Files 时普通用户无写权限导致日志写失败。</summary>
    private static string LogDirectory =>
        Path.Combine(AppDataDir, "Logs");

    /// <summary>当日操作日志文件名（operation_YYYY-MM-DD.log）。</summary>
    private static string TodayLogFileName =>
        "operation_" + DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) + ".log";

    public void AppendLog(string line)
    {
        var stamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + line;
        var action = () =>
        {
            // 最新的放在最前面（index 0），列表/文本框默认自上而下即「最新优先」。
            _log.Insert(0, stamp);
            while (_log.Count > 800)
                _log.RemoveAt(_log.Count - 1);
        };
        if (Application.Current?.Dispatcher != null && !Application.Current.Dispatcher.CheckAccess())
            Application.Current.Dispatcher.Invoke(action);
        else
            action();

        // 投递到后台批量写入器落盘（非阻塞；写入器为 null 时仅保留内存日志）。
        _fileLogger?.Enqueue(stamp);
    }

    /// <summary>
    /// 启动时把近 N 天的操作日志文件读回内存，使「运行日志」页在重启后仍能看到历史。
    /// 历史按时间正序追加到集合尾部（index 0 仍为最新），并清理超过保留天数的旧文件。
    /// </summary>
    private void LoadOperationLogHistory()
    {
        try
        {
            PruneOldLogFiles();
            var days = SettingsViewModel.Current.LogRetentionDays;
            if (days <= 0) return; // 0 = 永久保留，仍加载全部历史

            if (!Directory.Exists(LogDirectory)) return;
            var cutoff = DateTime.Today.AddDays(-(days - 1));
            var files = Directory.GetFiles(LogDirectory, "operation_*.log")
                .Where(f =>
                {
                    var name = Path.GetFileNameWithoutExtension(f);
                    // 解析文件名中的日期：operation_YYYY-MM-DD
                    var d = name.Length >= 20 ? name.Substring(10, 10) : "";
                    return DateTime.TryParse(d, out var fileDate) && fileDate >= cutoff;
                })
                .OrderBy(f => f) // 按日期升序，保证历史时间顺序
                .ToList();

            foreach (var f in files)
            {
                foreach (var line in File.ReadAllLines(f))
                    if (!string.IsNullOrEmpty(line))
                        _log.Add(line); // 追加到尾部（更旧），最新仍在 index 0
            }

            // 超过内存上限时从尾部（最旧）裁剪
            while (_log.Count > 800)
                _log.RemoveAt(_log.Count - 1);
        }
        catch { /* 加载历史失败不影响使用 */ }
    }

    /// <summary>删除超过「日志保留天数」的旧日志文件（0 天 = 永久保留，不删除）。</summary>
    private void PruneOldLogFiles()
    {
        try
        {
            var days = SettingsViewModel.Current.LogRetentionDays;
            if (days <= 0) return;
            if (!Directory.Exists(LogDirectory)) return;
            var cutoff = DateTime.Today.AddDays(-days);
            foreach (var f in Directory.GetFiles(LogDirectory, "operation_*.log"))
            {
                var name = Path.GetFileNameWithoutExtension(f);
                var d = name.Length >= 20 ? name.Substring(10, 10) : "";
                if (DateTime.TryParse(d, out var fileDate) && fileDate < cutoff)
                    File.Delete(f);
            }
        }
        catch { /* 清理失败忽略 */ }
    }

    public void SetConnected(bool connected, string? text = null)
    {
        IsConnected = connected;
        ConnectionStatusText = text ?? (connected ? "已连接 TIA Portal" : "未连接 TIA Portal");
    }
}
