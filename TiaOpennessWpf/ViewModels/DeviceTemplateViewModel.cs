using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using TiaOpennessWpf.Services;

namespace TiaOpennessWpf.ViewModels;

/// <summary>
/// 设备模板 页面视图模型：读取当前设备配置作为模板，参数化批量创建 N 个同构 IO 站。
/// 工作流：① 读取硬件配置 → 预览当前模板；
///        ② 填写设备名前缀 / 订货号(TypeIdentifier) / 起始IP / PROFINET 名前缀 / 数量 / 接口模式 / 子网；
///        ③ 循环调用 tia_add_device + tia_set_hardware_parameters(IP) + tia_set_profinet_device_name
///           + tia_set_interface_mode + tia_connect_interface_subnet。
/// 人机工效：未连项目/未选 PLC 时禁用生成并给出原因；实时预览将创建的设备清单；重名预检避免静默失败；
///          模板可保存/加载为 JSON 复用。
/// </summary>
public sealed class DeviceTemplateViewModel : ViewModelBase, Prism.Regions.INavigationAware
{
    private readonly MainViewModel _main;

    private string _templateText = "点「读取当前配置」从 TIA Portal 拉取现有硬件配置作为模板参考。";
    private string _namePrefix = "IO_Station_";
    private string _typeIdentifier = "";
    private string _startIp = "192.168.0.10";
    private string _startProfinetName = "io_station_";
    private int _count = 1;
    private string _interfaceMode = "IoController";
    private string _subnetName = "";
    private string _templateName = "";
    private string _statusText = string.Empty;
    private string _previewText = string.Empty;
    private string _generateHint = string.Empty;
    private bool _isBusy;

    private static readonly string TemplateDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TiaOpenness", "DeviceTemplates");

    public DeviceTemplateViewModel() : this(App.MainVm) { }

    public DeviceTemplateViewModel(MainViewModel main)
    {
        _main = main;
        LogLines = new ObservableCollection<string>();
        Subnets = new ObservableCollection<string>();
        SavedTemplates = new ObservableCollection<string>();

        LoadTemplateCmd = new RelayCommand(() => LoadTemplateAsync(),
            () => _main.IsMcpRunning && !string.IsNullOrEmpty(_main.SelectedPlc));
        GenerateCmd = new RelayCommand(() => GenerateAsync(),
            () => !IsBusy && string.IsNullOrEmpty(GenerateHint));
        SaveTemplateCmd = new RelayCommand(SaveTemplate, () => !string.IsNullOrWhiteSpace(TemplateName));
        ApplyTemplateCmd = new RelayCommand(ApplyTemplate, () => !string.IsNullOrWhiteSpace(SelectedSavedTemplate));
        RefreshSubnetsCmd = new RelayCommand(() => RefreshSubnetsAsync(), () => _main.IsMcpRunning);
        RefreshTemplatesCmd = new RelayCommand(RefreshTemplates);

        // 项目/PLC 状态变化时刷新闸门与提示（命名方法以便 Dispose 时退订，避免内存泄漏）
        _main.PropertyChanged += OnMainPropertyChanged;

        RefreshTemplates();
        UpdatePreview();
    }

    private void OnMainPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.SelectedPlc) or nameof(MainViewModel.IsMcpRunning))
        {
            OnPropertyChanged(nameof(GenerateHint));
            LoadTemplateCmd.RaiseCanExecuteChanged();
            GenerateCmd.RaiseCanExecuteChanged();
            RefreshSubnetsCmd.RaiseCanExecuteChanged();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _main.PropertyChanged -= OnMainPropertyChanged;
        }
        base.Dispose(disposing);
    }

    // ── INavigationAware：导航单例，避免重复订阅累积泄漏。 ──
    public void OnNavigatedTo(Prism.Regions.NavigationContext navigationContext) { }
    public bool IsNavigationTarget(Prism.Regions.NavigationContext navigationContext) => true;
    public void OnNavigatedFrom(Prism.Regions.NavigationContext navigationContext) { }

    // ── 属性 ──

    public string TemplateText
    {
        get => _templateText;
        set => Set(ref _templateText, value);
    }

    public string NamePrefix
    {
        get => _namePrefix;
        set { if (Set(ref _namePrefix, value)) { UpdatePreview(); OnPropertyChanged(nameof(GenerateHint)); } }
    }

    /// <summary>模板设备订货号(TypeIdentifier)，所有新设备共用此订货号。</summary>
    public string TypeIdentifier
    {
        get => _typeIdentifier;
        set { if (Set(ref _typeIdentifier, value)) { UpdatePreview(); OnPropertyChanged(nameof(GenerateHint)); } }
    }

    public string StartIp
    {
        get => _startIp;
        set { if (Set(ref _startIp, value)) { UpdatePreview(); } }
    }

    public string StartProfinetName
    {
        get => _startProfinetName;
        set { if (Set(ref _startProfinetName, value)) { UpdatePreview(); } }
    }

    public int Count
    {
        get => _count;
        set { if (Set(ref _count, value)) { UpdatePreview(); OnPropertyChanged(nameof(GenerateHint)); GenerateCmd.RaiseCanExecuteChanged(); } }
    }

    /// <summary>接口操作模式：IoController（主站）或 IoDevice（从站）。</summary>
    public string InterfaceMode
    {
        get => _interfaceMode;
        set { if (Set(ref _interfaceMode, value)) UpdatePreview(); }
    }

    /// <summary>目标子网名称（可空，留空则不连接子网）。</summary>
    public string SubnetName
    {
        get => _subnetName;
        set { if (Set(ref _subnetName, value)) UpdatePreview(); }
    }

    public string TemplateName
    {
        get => _templateName;
        set { if (Set(ref _templateName, value)) SaveTemplateCmd.RaiseCanExecuteChanged(); }
    }

    private string _selectedSavedTemplate = "";
    /// <summary>当前选中的已保存模板。ApplyTemplateCmd 可用性依赖它，必须通过 Set + 刷新命令。</summary>
    public string SelectedSavedTemplate
    {
        get => _selectedSavedTemplate;
        set { if (Set(ref _selectedSavedTemplate, value)) ApplyTemplateCmd.RaiseCanExecuteChanged(); }
    }

    public ObservableCollection<string> Subnets { get; }
    public ObservableCollection<string> SavedTemplates { get; }

    public string StatusText
    {
        get => _statusText;
        set => Set(ref _statusText, value);
    }

    /// <summary>将创建的设备清单预览（参数变化时实时更新）。</summary>
    public string PreviewText
    {
        get => _previewText;
        set => Set(ref _previewText, value);
    }

    /// <summary>生成按钮被禁用时的原因提示（人机工效：让用户知道为什么不能点）。</summary>
    public string GenerateHint
    {
        get
        {
            if (!_main.IsMcpRunning)
                return "MCP 未启动：请先在右下角状态栏启动 MCP 并连接 TIA Portal。";
            if (string.IsNullOrEmpty(_main.SelectedPlc))
                return "未选中 PLC：请先在「连接 / 项目」页打开项目并选中 PLC。";
            if (Count <= 0)
                return "创建数量必须大于 0。";
            if (!HasTemplate)
                return "请填写模板设备订货号(TypeIdentifier)。";
            return "";
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        set { if (Set(ref _isBusy, value)) GenerateCmd.RaiseCanExecuteChanged(); }
    }

    public ObservableCollection<string> LogLines { get; }

    private bool HasTemplate => !string.IsNullOrWhiteSpace(TypeIdentifier);

    // ── 命令 ──

    public RelayCommand LoadTemplateCmd { get; }
    public RelayCommand GenerateCmd { get; }
    public RelayCommand SaveTemplateCmd { get; }
    public RelayCommand ApplyTemplateCmd { get; }
    public RelayCommand RefreshSubnetsCmd { get; }
    public RelayCommand RefreshTemplatesCmd { get; }

    // ── 命令实现 ──

    private async Task LoadTemplateAsync()
    {
        var (text, isError) = await _main.RunAsync("tia_list_hardware_config", new(), "读取硬件配置模板");
        if (isError)
        {
            TemplateText = "读取失败: " + text;
            StatusText = "读取硬件配置失败";
            return;
        }
        TemplateText = string.IsNullOrWhiteSpace(text)
            ? "（当前项目无硬件配置，或未选中 PLC）"
            : text;
        StatusText = "已读取硬件配置，可参考其中的订货号(TypeIdentifier)填写下方参数。";
    }

    private async Task RefreshSubnetsAsync()
    {
        var (text, isError) = await _main.RunAsync("tia_list_subnets", new(), "列出子网");
        Subnets.Clear();
        if (isError) return;
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var t = line.Trim();
            if (!t.StartsWith("-")) continue;
            var name = t[1..].Trim();
            var bracket = name.IndexOf("  [");
            if (bracket > 0) name = name[..bracket].Trim();
            if (!string.IsNullOrWhiteSpace(name)) Subnets.Add(name);
        }
        StatusText = Subnets.Count == 0
            ? "未找到可用子网，可在「网络」页用 tia_create_subnet 创建。"
            : $"已加载 {Subnets.Count} 个子网。";
    }

    private void RefreshTemplates()
    {
        SavedTemplates.Clear();
        if (!Directory.Exists(TemplateDir)) return;
        foreach (var f in Directory.GetFiles(TemplateDir, "*.json"))
            SavedTemplates.Add(Path.GetFileNameWithoutExtension(f));
    }

    private void SaveTemplate()
    {
        var name = TemplateName.Trim();
        if (string.IsNullOrWhiteSpace(name)) return;
        try
        {
            Directory.CreateDirectory(TemplateDir);
            var cfg = new DeviceTemplateConfig
            {
                NamePrefix = NamePrefix,
                TypeIdentifier = TypeIdentifier,
                StartIp = StartIp,
                StartProfinetName = StartProfinetName,
                Count = Count,
                InterfaceMode = InterfaceMode,
                SubnetName = SubnetName,
            };
            var path = Path.Combine(TemplateDir, Sanitize(name) + ".json");
            File.WriteAllText(path, JsonSerializer.Serialize(cfg, new JsonSerializerOptions { WriteIndented = true }));
            RefreshTemplates();
            _main.Notify.Success("已保存模板：" + name);
        }
        catch (Exception ex)
        {
            _main.Notify.Warning("保存模板失败：" + MainViewModel.FriendlyExceptionMessage(ex), "保存失败");
        }
    }

    private void ApplyTemplate()
    {
        var name = SelectedSavedTemplate;
        if (string.IsNullOrWhiteSpace(name)) return;
        try
        {
            var path = Path.Combine(TemplateDir, name + ".json");
            if (!File.Exists(path)) return;
            var cfg = JsonSerializer.Deserialize<DeviceTemplateConfig>(File.ReadAllText(path));
            if (cfg == null) return;
            NamePrefix = cfg.NamePrefix;
            TypeIdentifier = cfg.TypeIdentifier;
            StartIp = cfg.StartIp;
            StartProfinetName = cfg.StartProfinetName;
            Count = cfg.Count;
            InterfaceMode = cfg.InterfaceMode;
            SubnetName = cfg.SubnetName;
            _main.Notify.Success("已载入模板：" + name);
        }
        catch (Exception ex)
        {
            _main.Notify.Warning("载入模板失败：" + MainViewModel.FriendlyExceptionMessage(ex), "载入失败");
        }
    }

    private static string Sanitize(string s) =>
        new string(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray()).Trim('_');

    /// <summary>实时预览将创建的设备清单。</summary>
    private void UpdatePreview()
    {
        if (Count <= 0 || string.IsNullOrWhiteSpace(StartIp))
        {
            PreviewText = "";
            return;
        }
        var ipParts = (StartIp ?? "").Split('.');
        if (ipParts.Length != 4 || !int.TryParse(ipParts[3], out int last))
        {
            PreviewText = "（起始 IP 格式不正确，应为 IPv4，如 192.168.0.10）";
            return;
        }
        var ipBase = ipParts[0] + "." + ipParts[1] + "." + ipParts[2] + ".";
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"将创建 {Count} 个设备（接口模式: {InterfaceMode}{(string.IsNullOrWhiteSpace(SubnetName) ? "" : "，子网: " + SubnetName)}）：");
        int shown = 0;
        for (int i = 0; i < Count; i++)
        {
            if (shown >= 12 && Count > 13)
            {
                sb.AppendLine($"  … 其余 {Count - shown} 个");
                break;
            }
            int idx = i + 1;
            sb.AppendLine($"  {NamePrefix}{idx}  IP={ipBase}{last + i}  PN={StartProfinetName}{idx}");
            shown++;
        }
        PreviewText = sb.ToString();
    }

    private async Task GenerateAsync()
    {
        if (IsBusy) return;
        if (string.IsNullOrEmpty(_main.SelectedPlc))
        {
            _main.Notify.Warning("请先在「连接 / 项目」页打开项目并选中 PLC。", "未选中 PLC");
            return;
        }

        if (string.IsNullOrWhiteSpace(TypeIdentifier))
        {
            StatusText = "请先填写模板设备订货号(TypeIdentifier)。";
            _main.Notify.Info(
                "请先在「模板设备订货号(TypeIdentifier)」中填写订货号。\n\n可先点「读取当前配置」从硬件配置预览中获取，例如：\nOrderNumber:6ES7 511-1AK02-0AB0/V2.9",
                "缺少订货号");
            return;
        }

        var ipParts = (StartIp ?? string.Empty).Split('.');
        if (ipParts.Length != 4 || !int.TryParse(ipParts[3], out int lastOctet))
        {
            StatusText = "起始 IP 格式不正确，应为 IPv4（如 192.168.0.10）。";
            _main.Notify.Warning("起始 IP 格式不正确，应为 IPv4 格式，如 192.168.0.10。", "IP 格式错误");
            return;
        }
        string ipBase = ipParts[0] + "." + ipParts[1] + "." + ipParts[2] + ".";

        // 重名预检：拉取现有设备名，跳过已存在的
        var existing = await LoadExistingDeviceNamesAsync();

        IsBusy = true;
        LogLines.Clear();
        StatusText = "开始批量生成 " + Count + " 个设备…";
        AppendLog("════════════════════════════════════");
        AppendLog("开始批量生成 " + Count + " 个设备");
        AppendLog("订货号: " + TypeIdentifier + "  接口模式: " + InterfaceMode
                  + (string.IsNullOrWhiteSpace(SubnetName) ? "" : "  子网: " + SubnetName));
        AppendLog("名称前缀: " + NamePrefix + "  IP 基址: " + ipBase + "*  PROFINET 前缀: " + StartProfinetName);
        AppendLog("════════════════════════════════════");

        int success = 0, skipped = 0;
        try
        {
            for (int i = 0; i < Count; i++)
            {
                int idx = i + 1;
                string deviceName = NamePrefix + idx;
                int ipLast = lastOctet + i;
                string ip = ipBase + ipLast;
                string pnName = StartProfinetName + idx;

                // 重名预检：已存在则跳过，避免静默失败
                if (existing.Contains(deviceName))
                {
                    AppendLog("[" + idx + "/" + Count + "] ⏭ 已存在，跳过: " + deviceName);
                    skipped++;
                    continue;
                }

                AppendLog("[" + idx + "/" + Count + "] " + deviceName + "  IP=" + ip + "  PN=" + pnName);
                StatusText = "正在创建 " + deviceName + " (" + idx + "/" + Count + ")…";

                // ① 添加设备
                var (addText, addErr) = await _main.RunAsync("tia_add_device",
                    new() { ["typeIdentifier"] = (object?)TypeIdentifier, ["name"] = (object?)deviceName },
                    "添加设备: " + deviceName);
                if (addErr)
                {
                    AppendLog("   ✗ 添加设备失败: " + addText.Trim());
                    continue;
                }
                AppendLog("   ✓ 设备已添加");

                // ② 设置 IP 地址
                var (ipText, ipErr) = await _main.RunAsync("tia_set_hardware_parameters",
                    new() { ["deviceName"] = (object?)deviceName, ["propValues"] = (object?)("IpAddress=" + ip + ",SubnetMask=255.255.255.0") },
                    "设置 IP: " + deviceName + " → " + ip);
                if (ipErr)
                    AppendLog("   ⚠ 设置 IP 失败: " + ipText.Trim());
                else
                    AppendLog("   ✓ IP 已设置: " + ip);

                // ③ 设置 PROFINET 设备名
                var (pnText, pnErr) = await _main.RunAsync("tia_set_profinet_device_name",
                    new() { ["deviceName"] = (object?)deviceName, ["profinetName"] = (object?)pnName },
                    "设置 PROFINET 名: " + deviceName + " → " + pnName);
                if (pnErr)
                    AppendLog("   ⚠ 设置 PROFINET 名失败: " + pnText.Trim());
                else
                    AppendLog("   ✓ PROFINET 名已设置: " + pnName);

                // ④ 设置接口模式
                var (modeText, modeErr) = await _main.RunAsync("tia_set_interface_mode",
                    new() { ["deviceName"] = (object?)deviceName, ["mode"] = (object?)InterfaceMode },
                    "设置接口模式: " + deviceName + " → " + InterfaceMode);
                if (modeErr)
                    AppendLog("   ⚠ 设置接口模式失败: " + modeText.Trim());
                else
                    AppendLog("   ✓ 接口模式: " + InterfaceMode);

                // ⑤ 连接到子网（可选）
                if (!string.IsNullOrWhiteSpace(SubnetName))
                {
                    var (subText, subErr) = await _main.RunAsync("tia_connect_interface_subnet",
                        new() { ["deviceName"] = (object?)deviceName, ["subnetName"] = (object?)SubnetName },
                        "连接子网: " + deviceName + " → " + SubnetName);
                    if (subErr)
                        AppendLog("   ⚠ 连接子网失败: " + subText.Trim() + "（可到「网络」页手动连接）");
                    else
                        AppendLog("   ✓ 已连接到子网: " + SubnetName);
                }

                success++;
                AppendLog("   ── " + deviceName + " 完成 ──");
            }

            AppendLog("════════════════════════════════════");
            var summary = $"批量生成完成：成功 {success}/{Count}";
            if (skipped > 0) summary += $"，跳过已存在 {skipped}";
            AppendLog(summary);
            StatusText = summary + "（详见下方日志）";

            if (success > 0)
                _main.Notify.Success(summary);
            else
                _main.Notify.Warning("全部失败或未创建任何设备，请检查订货号 / 项目状态。");
        }
        catch (Exception ex)
        {
            AppendLog("✗ 批量生成异常: " + MainViewModel.FriendlyExceptionMessage(ex));
            StatusText = "批量生成异常: " + MainViewModel.FriendlyExceptionMessage(ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>拉取项目中已有设备名，用于重名预检（失败则返回空集，降级为运行时判断）。</summary>
    private async Task<HashSet<string>> LoadExistingDeviceNamesAsync()
    {
        var set = new HashSet<string>();
        try
        {
            var (text, err) = await _main.RunAsync("tia_list_devices", new(), "列出设备（重名预检）");
            if (err || string.IsNullOrWhiteSpace(text)) return set;
            foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var t = line.Trim();
                if (t.StartsWith("-")) t = t[1..].Trim();
                // 截掉可能的类型/说明后缀
                var sp = t.IndexOf(' ');
                if (sp > 0) t = t[..sp].Trim();
                if (!string.IsNullOrWhiteSpace(t)) set.Add(t);
            }
        }
        catch { /* 预检失败不阻断生成 */ }
        return set;
    }

    private void AppendLog(string line)
    {
        var stamp = DateTime.Now.ToString("HH:mm:ss");
        var action = () => LogLines.Add(stamp + "  " + line);
        if (Application.Current?.Dispatcher != null && !Application.Current.Dispatcher.CheckAccess())
            Application.Current.Dispatcher.BeginInvoke(action);   // 异步投递，避免 UI 繁忙时阻塞后台线程
        else
            action();
    }
}

/// <summary>设备模板参数（用于保存/加载为 JSON）。</summary>
public sealed class DeviceTemplateConfig
{
    public string NamePrefix { get; set; } = "IO_Station_";
    public string TypeIdentifier { get; set; } = "";
    public string StartIp { get; set; } = "192.168.0.10";
    public string StartProfinetName { get; set; } = "io_station_";
    public int Count { get; set; } = 1;
    public string InterfaceMode { get; set; } = "IoController";
    public string SubnetName { get; set; } = "";
}
