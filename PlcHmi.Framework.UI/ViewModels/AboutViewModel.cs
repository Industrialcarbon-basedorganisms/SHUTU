using Prism.Mvvm;

namespace PlcHmi.Framework.UI.ViewModels;

/// <summary>
/// 关于/版本信息 ViewModel —— 框架级可复用组件。
///
/// 显示应用名称、版本、框架信息、运行环境、点表配置版本等。
/// 宿主通过 InfoProvider 委托注入应用特定的信息（名称/版本/厂商等）。
/// </summary>
public sealed class AboutViewModel : BindableBase
{
    /// <summary>
    /// 应用信息提供委托：宿主注入，返回 AboutInfo 快照。
    /// null 时 VM 用默认占位值。
    /// </summary>
    public Func<AboutInfo>? InfoProvider { get; set; }

    // ===== 应用信息 =====
    private string _appName = "上位机应用";
    public string AppName { get => _appName; private set => SetProperty(ref _appName, value); }

    private string _appVersion = "—";
    public string AppVersion { get => _appVersion; private set => SetProperty(ref _appVersion, value); }

    private string _vendor = "—";
    public string Vendor { get => _vendor; private set => SetProperty(ref _vendor, value); }

    // ===== 框架信息 =====
    private string _frameworkName = "PlcHmi.Framework";
    public string FrameworkName { get => _frameworkName; private set => SetProperty(ref _frameworkName, value); }

    private string _frameworkVersion = "—";
    public string FrameworkVersion { get => _frameworkVersion; private set => SetProperty(ref _frameworkVersion, value); }

    private string _configVersion = "—";
    public string ConfigVersion { get => _configVersion; private set => SetProperty(ref _configVersion, value); }

    // ===== 运行环境 =====
    private string _runtimeVersion = "—";
    public string RuntimeVersion { get => _runtimeVersion; private set => SetProperty(ref _runtimeVersion, value); }

    private string _osVersion = "—";
    public string OsVersion { get => _osVersion; private set => SetProperty(ref _osVersion, value); }

    private string _machineName = "—";
    public string MachineName { get => _machineName; private set => SetProperty(ref _machineName, value); }

    private string _processBitness = "—";
    public string ProcessBitness { get => _processBitness; private set => SetProperty(ref _processBitness, value); }

    public AboutViewModel()
    {
        RefreshRuntimeInfo();
    }

    /// <summary>从 InfoProvider 加载应用信息（宿主注入）。</summary>
    public void LoadAppInfo()
    {
        var info = InfoProvider?.Invoke();
        if (info is null) return;

        AppName = info.AppName ?? AppName;
        AppVersion = info.AppVersion ?? AppVersion;
        Vendor = info.Vendor ?? Vendor;
        FrameworkName = info.FrameworkName ?? FrameworkName;
        FrameworkVersion = info.FrameworkVersion ?? FrameworkVersion;
        ConfigVersion = info.ConfigVersion ?? ConfigVersion;
    }

    /// <summary>刷新运行时环境信息（每次显示页面时调用，反映最新状态）。</summary>
    public void RefreshRuntimeInfo()
    {
        RuntimeVersion = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription;
        OsVersion = System.Runtime.InteropServices.RuntimeInformation.OSDescription;
        MachineName = Environment.MachineName;
        ProcessBitness = Environment.Is64BitProcess ? "64-bit" : "32-bit";
    }
}

/// <summary>
/// 关于页面应用信息快照（宿主填充）。
/// </summary>
public sealed class AboutInfo
{
    /// <summary>应用名称。</summary>
    public string? AppName { get; set; }

    /// <summary>应用版本号。</summary>
    public string? AppVersion { get; set; }

    /// <summary>厂商/开发方。</summary>
    public string? Vendor { get; set; }

    /// <summary>框架名称。</summary>
    public string? FrameworkName { get; set; }

    /// <summary>框架版本号。</summary>
    public string? FrameworkVersion { get; set; }

    /// <summary>点表配置版本号。</summary>
    public string? ConfigVersion { get; set; }
}
