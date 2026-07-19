using System.IO;
using System.Threading;
using System.Windows;
using Prism.DryIoc;
using Prism.Ioc;
using Prism.Regions;
using PlcHmi.Framework.UI.Themes;
using TiaOpennessWpf.Services;
using TiaOpennessWpf.ViewModels;
using TiaOpennessWpf.Views;

namespace TiaOpennessWpf;

/// <summary>
/// 基于 Prism（DryIoc 容器，8.1.97 开源版）的应用程序。
/// 导航采用区域（Region）模式：MainWindow 持有名为 MainRegion 的 ContentControl，
/// 左侧导航菜单通过 IRegionManager.RequestNavigate 切换各页面视图。
/// </summary>
public partial class App : PrismApplication
{
    /// <summary>全局共享的主视图模型（页面通过它访问 MCP 客户端与日志）。在 CreateShell 中由容器解析赋值。</summary>
    public static MainViewModel MainVm { get; private set; } = null!;

    /// <summary>单实例 Mutex 字段：必须作为静态字段持有，进程运行期间不能被 GC 回收。</summary>
    private static Mutex? _singleInstanceMutex;

    /// <summary>
    /// 单实例检查。返回 false 表示已有实例在运行 —— 此时尝试激活其窗口后中止启动。
    /// 双开会导致两个 WPF 进程抢同一个 MCP 端口（默认 5180），后者 KillExistingServerProcesses
    /// 会杀掉前者的 MCP 子进程，造成前者所有工具调用失败。所以必须互斥。
    /// </summary>
    protected override void OnStartup(StartupEventArgs e)
    {
        // 命名 Mutex：Global 前缀保证跨会话；名称带产品前缀避免与其它应用冲突。
        _singleInstanceMutex = new Mutex(initiallyOwned: true, name: @"Global\TiaOpennessWpf_SingleInstance",
                                         createdNew: out bool firstInstance);
        if (!firstInstance)
        {
            // 已有实例：告知用户后直接退出（无法可靠跨进程激活窗口，避免引入 P/Invoke 复杂度）。
            MessageBox.Show("枢途已经在运行了。\n\n请从任务栏或开始菜单切回已打开的实例。",
                            "枢途", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }
        base.OnStartup(e);
    }

    protected override Window CreateShell()
    {
        // 全局异常捕获：把完整堆栈写入 %LOCALAPPDATA%\TiaOpennessWpf\crash.log 便于排障。
        DispatcherUnhandledException += (s, e) =>
        {
            ViewModels.MainViewModel.WriteCrashLog($"DispatcherUnhandledException\n{e.Exception}\n\n");
            // 分类处理：仅 IO/网络等临时性异常允许继续运行；结构性异常（NRE/InvalidOp/ArgumentException
            // 等通常意味着 UI/绑定已损坏）继续运行会让用户在半崩溃状态操作，反而更危险 —— 弹框退出更安全。
            if (IsTransientException(e.Exception))
            {
                e.Handled = true;
            }
            else
            {
                try
                {
                    MessageBox.Show(
                        "程序遇到意外错误，已记录到崩溃日志。\n\n" + MainViewModel.FriendlyExceptionMessage(e.Exception) +
                        "\n\n崩溃日志位置：%LOCALAPPDATA%\\TiaOpennessWpf\\crash.log\n程序将退出。",
                        "枢途 遇到问题", MessageBoxButton.OK, MessageBoxImage.Error);
                }
                catch { /* 弹框本身失败也不影响崩溃日志已写入 */ }
                e.Handled = false; // 让 WPF 终止进程
            }
        };
        AppDomain.CurrentDomain.UnhandledException += (s, e) =>
        {
            if (e.ExceptionObject is Exception ex)
                ViewModels.MainViewModel.WriteCrashLog($"AppDomain.UnhandledException\n{ex}\n\n");
        };
        // async/Task 中未观察的异常不会进上面两个处理器，单独订阅。
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (s, e) =>
        {
            ViewModels.MainViewModel.WriteCrashLog($"TaskScheduler.UnobservedTaskException\n{e.Exception}\n\n");
            e.SetObserved(); // 防止未观察异常导致进程终止
        };

        MainVm = Container.Resolve<MainViewModel>();
        SettingsViewModel.Current = Container.Resolve<SettingsViewModel>();
        // 容器创建了新实例（默认值），需从磁盘恢复已保存的设置
        SettingsViewModel.Current.ReloadFromDisk();
        // 将 HardwareViewModel 单例注入 MainViewModel，方便各页面通过 _main.HardwareVm 刷新设备列表。
        MainVm.HardwareVm = Container.Resolve<HardwareViewModel>();
        return Container.Resolve<MainWindow>();
    }

    /// <summary>
    /// 判断异常是否为"临时性可恢复"类型（IO/网络/超时类）。
    /// 仅这类异常允许 UI 线程继续运行；结构性异常（NRE/InvalidOp/参数错）必须退出。
    /// </summary>
    private static bool IsTransientException(Exception ex)
    {
        // 剥去外层包装（TargetInvocationException 等）找根因
        while (ex.InnerException != null && !(ex is System.IO.IOException ||
               ex is System.Net.WebException || ex is System.Net.Http.HttpRequestException ||
               ex is System.TimeoutException || ex is System.Net.Sockets.SocketException ||
               ex is System.OperationCanceledException))
        {
            ex = ex.InnerException;
        }
        return ex is System.IO.IOException ||
               ex is System.Net.WebException ||
               ex is System.Net.Http.HttpRequestException ||
               ex is System.TimeoutException ||
               ex is System.Net.Sockets.SocketException ||
               ex is System.OperationCanceledException;
    }

    protected override void RegisterTypes(IContainerRegistry containerRegistry)
    {
        // 共享服务注册为单例：所有页面注入到的是同一个实例。
        containerRegistry.RegisterSingleton<MainViewModel>();
        containerRegistry.RegisterSingleton<SettingsViewModel>();
        containerRegistry.RegisterSingleton<HardwareViewModel>();
        // 统一通知服务（Toast 浮层）：全局只能有一个实例。
        // MainViewModel.Notify 直接用静态 NotificationService.Instance，
        // 因此 DI 必须解析到同一个 Instance，否则注入方会拿到不同实例。
        containerRegistry.RegisterInstance<INotificationService>(NotificationService.Instance);
        containerRegistry.RegisterInstance<NotificationService>(NotificationService.Instance);

        // 各页面视图注册到区域导航（导航键 = 类型名，如 "ConnectionView"）。
        // ── 离线工具 ──
        containerRegistry.RegisterForNavigation<VersionControlView>();
        containerRegistry.RegisterForNavigation<TagEditorView>();
        containerRegistry.RegisterForNavigation<AuditView>();
        containerRegistry.RegisterForNavigation<DocExportView>();
        // ── 在线操作 ──
        containerRegistry.RegisterForNavigation<ConnectionView>();
        containerRegistry.RegisterForNavigation<HardwareView>();
        containerRegistry.RegisterForNavigation<UdtView>();
        containerRegistry.RegisterForNavigation<LibraryView>();
        containerRegistry.RegisterForNavigation<VariablesView>();
        // 变量表管理合并页（承载在线编辑 VariablesView + 离线导入 TagEditorView 双模式）
        containerRegistry.RegisterForNavigation<TagManagementView>();
        containerRegistry.RegisterForNavigation<BlocksView>();
        containerRegistry.RegisterForNavigation<TechnologyObjectView>();
        containerRegistry.RegisterForNavigation<HmiView>();
        containerRegistry.RegisterForNavigation<CollaborationView>();
        containerRegistry.RegisterForNavigation<GeneratorView>();
        containerRegistry.RegisterForNavigation<BuildView>();
        containerRegistry.RegisterForNavigation<OnlineView>();
        containerRegistry.RegisterForNavigation<ProjectSyncView>();
        containerRegistry.RegisterForNavigation<DeviceTemplateView>();
        containerRegistry.RegisterForNavigation<AdvancedHubView>();
        containerRegistry.RegisterForNavigation<HmiUnifiedView>();
        // ── 系统 ──
        containerRegistry.RegisterForNavigation<SettingsView>();
        containerRegistry.RegisterForNavigation<LogView>();
        containerRegistry.RegisterForNavigation<AboutView>();
        containerRegistry.RegisterForNavigation<AiSetupView>();

        // 二级页面（BaseDialog 承载，不注册为导航页）：
        // 网络与连接 / 块保护与单元 / 代码预览 / 交叉引用 / 导入导出中心 / 证书与安全 / 诊断 / 运行日志。
    }

    protected override void OnInitialized()
    {
        base.OnInitialized();
        ThemeManager.Initialize(this, "TiaOpennessWpf", dark: false);
        // 默认导航到"变量表"（程序开发首页），并同步导航栏选中状态。
        var rm = Container.Resolve<IRegionManager>();
        rm.RequestNavigate("MainRegion", "TagManagementView");
        MainVm.CurrentNav = MainVm.NavItems.FirstOrDefault(n => n.View == "TagManagementView");
    }
}
