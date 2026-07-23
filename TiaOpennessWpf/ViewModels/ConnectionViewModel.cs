using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using Microsoft.Win32;
using Prism.Regions;
using TiaOpennessWpf.Services;
using TiaOpennessWpf.Views;

namespace TiaOpennessWpf.ViewModels;

/// <summary>
/// 连接 / 项目 页面视图模型：打开/新建项目、连接运行实例。
/// 项目中的设备列表已移至 HardwareViewModel。
/// Openness 运行环境检测已移至主窗口状态栏弹窗（与 MCP 弹窗一致）。
/// 实现 INavigationAware：导航进入本页时自动刷新项目信息。
/// </summary>
public sealed class ConnectionViewModel : ViewModelBase, INavigationAware
{
    private readonly MainViewModel _main;

    private string _projectPath = string.Empty;
    private string _projectDir = string.Empty;
    private string _projectName = string.Empty;
    private string _projectInfo = "点「刷新信息」读取当前项目的名称、路径、版本、设备数量与选中的 PLC。";
    private bool _isBusy;

    private readonly ObservableCollection<InfoItem> _projectInfoItems = new();

    public ConnectionViewModel() : this(App.MainVm!)
    {
        if (App.MainVm == null)
            System.Diagnostics.Trace.WriteLine("[ConnectionVM] App.MainVm is null in design-time constructor");
    }

    public ConnectionViewModel(MainViewModel main)
    {
        _main = main;
        ParseProjectInfo(_projectInfo);
        OpenProjectCmd = new RelayCommand(OpenProjectAsync, () => !IsBusy);
        CreateProjectCmd = new RelayCommand(CreateProjectAsync, () => !IsBusy);
        AttachCmd = new RelayCommand(AttachAsync, () => !IsBusy);
        BrowseProjectCmd = new RelayCommand(BrowseProject);
        BrowseDirCmd = new RelayCommand(BrowseDir);
        RefreshInfoCmd = new RelayCommand(RefreshInfoAsync, () => !IsBusy);
    }

    public string ProjectPath { get => _projectPath; set => Set(ref _projectPath, value); }
    public string ProjectDir { get => _projectDir; set => Set(ref _projectDir, value); }
    public string ProjectName { get => _projectName; set => Set(ref _projectName, value); }

    public string ProjectInfo
    {
        get => _projectInfo;
        set
        {
            if (!Set(ref _projectInfo, value)) return;
            ParseProjectInfo(_projectInfo);
        }
    }

    public ObservableCollection<InfoItem> ProjectInfoItems => _projectInfoItems;

    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (!Set(ref _isBusy, value)) return;
            OpenProjectCmd.RaiseCanExecuteChanged();
            CreateProjectCmd.RaiseCanExecuteChanged();
            AttachCmd.RaiseCanExecuteChanged();
            RefreshInfoCmd.RaiseCanExecuteChanged();
        }
    }

    public RelayCommand OpenProjectCmd { get; }
    public RelayCommand CreateProjectCmd { get; }
    public RelayCommand AttachCmd { get; }
    public RelayCommand BrowseProjectCmd { get; }
    public RelayCommand BrowseDirCmd { get; }
    public RelayCommand RefreshInfoCmd { get; }

    // ---------------------------------------------------------------------
    // 路径选择
    // ---------------------------------------------------------------------

    private void BrowseProject()
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择 TIA Portal 项目",
            Filter = "TIA Portal 项目|*.ap15;*.ap15_1;*.ap16;*.ap17;*.ap18;*.ap19;*.ap20;*.ap21;*.ap2x;*.ap*|所有文件|*.*",
            CheckFileExists = true,
        };
        if (dlg.ShowDialog() == true)
            ProjectPath = dlg.FileName;
    }

    private void BrowseDir()
    {
        // WPF 无内置文件夹对话框，用 OpenFileDialog 关闭文件名校验来选取目录。
        var dlg = new OpenFileDialog
        {
            Title = "选择项目所在文件夹",
            CheckFileExists = false,
            ValidateNames = false,
            FileName = "选择此文件夹作为项目目录",
        };
        if (dlg.ShowDialog() == true)
        {
            var dir = Path.GetDirectoryName(dlg.FileName);
            if (!string.IsNullOrEmpty(dir))
                ProjectDir = dir;
        }
    }

    // ---------------------------------------------------------------------
    // 项目操作
    // ---------------------------------------------------------------------

    private async Task OpenProjectAsync()
    {
        if (string.IsNullOrWhiteSpace(ProjectPath)) { _main.AppendLog("请先选择项目路径（可点击“浏览…”）。"); return; }
        IsBusy = true;
        try
        {
            // 破解 TIA Openness 进程级版本锁定：打开前确保 MCP 子进程加载的内核版本与项目 .apXX 版本一致，
            // 否则以目标版本重启子进程（版本经环境变量 TIA_TARGET_VERSION 传给全新子进程，在其加载 Openness 之前定向）。
            var target = ParseVersionFromPath(ProjectPath);
            if (target != null)
                await EnsureOpennessVersionAsync(target);

            var (text, err) = await _main.RunAsync("tia_open_project",
                new() { ["projectPath"] = ProjectPath }, "打开项目 " + ProjectPath, showBusy: false);
            if (!err) { _main.SetConnected(true, "已打开项目"); await _main.HardwareVm.RefreshDevicesAsync(); await RefreshInfoCoreAsync(); _main.Notify.Success("已打开项目：" + ProjectPath); }
            else if (text != "MCP 服务未启动")
            {
                // 兜底：重启后仍失败，多为本机未安装对应版本运行时（区别于版本锁定错误）。
                _main.Notify.Warning("打开项目失败：" + text
                    + (target != null ? "（若本机未安装 TIA Portal V" + target + " 运行时，则无法打开该版本项目）" : ""));
            }
        }
        finally { IsBusy = false; }
    }

    /// <summary>确保 MCP 子进程加载的 Openness 内核版本与目标项目版本一致：
    /// 未启动→按目标版本启动全新子进程；已启动但未锁定内核→无需处理（进程内定向即可）；
    /// 已锁定且版本不同→Toast 提示并以目标版本强制重启子进程（继承新环境变量）。</summary>
    private async Task EnsureOpennessVersionAsync(string target)
    {
        // 情形一：MCP 未启动——以目标版本环境变量启动全新子进程，其 AssemblyResolve 将按此版本加载内核。
        if (!_main.IsMcpRunning)
        {
            System.Environment.SetEnvironmentVariable("TIA_TARGET_VERSION", target);
            await _main.EnsureStartedAsync();
            _main.IsMcpRunning = _main.Client.IsStarted;
            return;
        }

        // 情形二：MCP 已启动——查询会话已锁定的内核版本（tia_session_version 为纯静态查询，不会加载 Openness）。
        string? loaded = null;
        bool opennessLoaded = false;
        try
        {
            var (json, isErr) = await _main.Client.CallToolAsync("tia_session_version", new());
            if (!isErr && !string.IsNullOrWhiteSpace(json))
            {
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.TryGetProperty("opennessLoaded", out var ol))
                    opennessLoaded = ol.ValueKind == System.Text.Json.JsonValueKind.True;
                if (root.TryGetProperty("apiVersion", out var av) && av.ValueKind == System.Text.Json.JsonValueKind.String)
                    loaded = av.GetString();
            }
        }
        catch { /* 查询失败按“未锁定”处理，交由 MCP 端安全网兜底 */ }

        // 未锁定内核：进程内 SetFromProjectPath 会在加载前正确定向，无需重启。
        if (!opennessLoaded) return;
        // 已锁定且版本一致：直接打开。
        if (SameVersion(loaded, target)) return;

        // 已锁定且版本不同：Toast 提示 + 强制覆盖目标版本 env + 重启子进程（继承新 env，ReconfigureAndConnectAsync 会更新 IsMcpRunning）。
        var loadedDisp = string.IsNullOrWhiteSpace(loaded) ? "未知" : loaded!;
        _main.Notify.Warning("检测到项目 V" + target + " 与当前会话 V" + loadedDisp
            + " 不同，正在切换 Openness 版本并重启服务…");
        System.Environment.SetEnvironmentVariable("TIA_TARGET_VERSION", target);
        await _main.ReconfigureAndConnectAsync();
    }

    /// <summary>由项目文件路径推断目标版本字符串（镜像 MCP 端逻辑）：.ap16→"16"、.ap15_1→"15.1"。无法解析返回 null。</summary>
    private static string? ParseVersionFromPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var ext = Path.GetExtension(path);
        if (string.IsNullOrEmpty(ext)) return null;
        ext = ext.TrimStart('.');
        if (ext.StartsWith("ap", System.StringComparison.OrdinalIgnoreCase) && ext.Length > 2)
            ext = ext.Substring(2); // "16" / "15_1"
        var v = NormalizeVersion(ext);
        if (v == null) return null;
        return v.Value.minor > 0 ? v.Value.major + "." + v.Value.minor : v.Value.major.ToString();
    }

    /// <summary>解析 "16" / "15_1" / "V15.1" / "18.0" → (major, minor)。镜像 MCP OpennessVersionPreference.Parse。</summary>
    private static (int major, int minor)? NormalizeVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var s = text.Trim().TrimStart('V', 'v').Replace('_', '.');
        var parts = s.Split('.');
        if (parts.Length == 0 || !int.TryParse(parts[0], out var major) || major <= 0) return null;
        int minor = 0;
        if (parts.Length > 1) int.TryParse(parts[1], out minor);
        return (major, minor);
    }

    /// <summary>比较两个版本字符串的 major.minor 是否相同。</summary>
    private static bool SameVersion(string? a, string? b)
    {
        var va = NormalizeVersion(a);
        var vb = NormalizeVersion(b);
        return va.HasValue && vb.HasValue && va.Value.major == vb.Value.major && va.Value.minor == vb.Value.minor;
    }

    private async Task CreateProjectAsync()
    {
        if (string.IsNullOrWhiteSpace(ProjectDir) || string.IsNullOrWhiteSpace(ProjectName))
        { _main.AppendLog("请填写项目文件夹与名称"); return; }
        IsBusy = true;
        try
        {
            var (text, err) = await _main.RunAsync("tia_create_project",
                new() { ["directory"] = ProjectDir, ["projectName"] = ProjectName }, "新建项目 " + ProjectName, showBusy: false);
            if (!err) { _main.SetConnected(true, "已创建项目 " + ProjectName); await _main.HardwareVm.RefreshDevicesAsync(); await RefreshInfoCoreAsync(); _main.Notify.Success("已创建项目：" + ProjectName); }
            else if (text != "MCP 服务未启动") _main.Notify.Warning("创建项目失败：" + text);
        }
        finally { IsBusy = false; }
    }

    private async Task AttachAsync()
    {
        IsBusy = true;
        try
        {
            var (text, err) = await _main.RunAsync("tia_attach", new(), "连接运行中的 TIA Portal 实例", showBusy: false);
            if (!err) { _main.SetConnected(true, "已连接到运行实例"); await _main.HardwareVm.RefreshDevicesAsync(); await RefreshInfoCoreAsync(); _main.Notify.Success("已连接到运行中的 TIA Portal 实例"); }
            else if (text != "MCP 服务未启动") _main.Notify.Warning("连接实例失败：" + text);
        }
        finally { IsBusy = false; }
    }

    private async Task RefreshInfoAsync()
    {
        IsBusy = true;
        try { await RefreshInfoCoreAsync(); }
        finally { IsBusy = false; }
    }

    /// <summary>弹窗打开时后台拉取项目信息：不切换忙态，避免“一打开就转进度条”。仅已连接时由主窗口调用。</summary>
    public async Task RefreshInfoSilentlyAsync()
    {
        await RefreshInfoCoreAsync();
    }

    /// <summary>读取项目信息核心逻辑（不切换忙态，供其他操作内部复用，避免忙态被提前复位）。</summary>
    private async Task RefreshInfoCoreAsync()
    {
        var (text, _) = await _main.RunAsync("tia_get_project_info", new(), "读取项目信息", showBusy: false);
        ProjectInfo = text;
    }

    /// <summary>将 tia_get_project_info 返回的纯文本解析为「标签 / 值」结构化列表，便于界面着色与对齐。</summary>
    private void ParseProjectInfo(string text)
    {
        _projectInfoItems.Clear();
        if (string.IsNullOrWhiteSpace(text)) return;

        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (string.IsNullOrEmpty(line)) continue;
            if (line.EndsWith(":")) continue; // 跳过 "项目信息:" 之类的小节标题（卡片已有标题）

            var idx = line.IndexOf(':');
            if (idx > 0)
            {
                _projectInfoItems.Add(new InfoItem
                {
                    Label = line.Substring(0, idx).Trim(),
                    Value = line.Substring(idx + 1).Trim(),
                });
            }
            else
            {
                // 无冒号行（如提示语）归为整行说明
                _projectInfoItems.Add(new InfoItem { Label = string.Empty, Value = line });
            }
        }
    }

    // ---------------------------------------------------------------------
    // Prism 区域导航
    // ---------------------------------------------------------------------

    public void OnNavigatedTo(NavigationContext navigationContext)
    {
    }

    public bool IsNavigationTarget(NavigationContext navigationContext) => true;

    public void OnNavigatedFrom(NavigationContext navigationContext) { }
}

/// <summary>项目信息的一条「标签 / 值」记录，供界面着色与对齐。</summary>
public sealed class InfoItem
{
    public string Label { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
}
