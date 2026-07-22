using System.Collections.ObjectModel;
using System.Windows;
using TiaOpennessWpf.Collections;
using TiaOpennessWpf.Views;

namespace TiaOpennessWpf.ViewModels;

/// <summary>
/// 硬件配置 页面视图模型：管理项目中的设备列表（PLC 选择、添加 PLC），
/// 同时承载添加 PLC 弹窗内的硬件目录搜索（Filter / TreeRoot / SelectedItem）。
/// </summary>
public sealed class HardwareViewModel : ViewModelBase
{
    private readonly MainViewModel _main;
    private string _filter = string.Empty;
    private string _deviceName = "PLC_1";
    private string _statusText =
        "输入关键字（如 1516、ET200SP、CPU）后点「搜索」；点「列出全部」可展示整个硬件目录（可能较多）。";
    private bool _isBusy;
    private HardwareItem? _selectedItem;

    // 设备列表（从连接项目页迁移到硬件配置页）
    private readonly ObservableCollection<string> _devices = new();
    private string? _selectedDevice;

    // 添加 PLC 弹窗所需字段（从 ConnectionViewModel 迁移）
    private string _mlfb = "OrderNumber:6ES7 511-1AK02-0AB0/V2.9";
    private string _plcName = "PLC_1";
    private string? _selectedHardwareTypeIdentifier;



    // 设备 / 网络补充操作所需字段
    private string _deleteDeviceName = string.Empty;
    private string _plugDeviceName = string.Empty;
    private string _plugTypeIdentifier = string.Empty;
    private string _plugModuleName = string.Empty;
    private string _plugPositionText = string.Empty;
    private string _subnetName = "PROFINET_1";
    private string _subnetType = string.Empty;
    private string _subnetsResult = "点「列出子网」查看项目中的网络。";
    private string _interfaceDeviceName = string.Empty;
    private string _interfaceMode = "IoController";

    // 防止“列出全部”返回超大规模目录时卡死 UI，做上限截断。
    private const int MaxItems = 5000;

    public HardwareViewModel() : this(App.MainVm) { }

    public HardwareViewModel(MainViewModel main)
    {
        _main = main;
        SearchCmd = new RelayCommand(() => SearchAsync(false), () => !IsBusy);
        ShowAllCmd = new RelayCommand(() => SearchAsync(true), () => !IsBusy);
        ListDevicesCmd = new RelayCommand(RefreshDevicesAsync, () => !IsBusy);
        SelectPlcCmd = new RelayCommand(SelectPlcAsync, () => !IsBusy && SelectedDevice != null);
        OpenAddPlcCmd = new RelayCommand(OpenAddPlc);
        OpenNetworkCmd = new RelayCommand(() => _main.ShowDialogWithMask(new BaseDialog("网络与连接", new NetworkView(), 840, 600)));
        CopyCmd = new RelayCommand(CopySelected, () => SelectedItem != null);
        AddToProjectCmd = new RelayCommand(() => AddToProjectAsync(),
            () => SelectedItem != null && !IsBusy);
        DeleteDeviceCmd = new RelayCommand(() => DeleteDeviceAsync(),
            () => !IsBusy && !string.IsNullOrWhiteSpace(DeleteDeviceName));
        PlugModuleCmd = new RelayCommand(() => PlugModuleAsync(),
            () => !IsBusy && !string.IsNullOrWhiteSpace(PlugDeviceName) && !string.IsNullOrWhiteSpace(PlugTypeIdentifier));
        CreateSubnetCmd = new RelayCommand(() => CreateSubnetAsync(),
            () => !IsBusy && !string.IsNullOrWhiteSpace(SubnetName));
        ListSubnetsCmd = new RelayCommand(() => ListSubnetsAsync(), () => !IsBusy);
        SetInterfaceCmd = new RelayCommand(() => SetInterfaceAsync(),
            () => !IsBusy && !string.IsNullOrWhiteSpace(InterfaceDeviceName));
        ListHwConfigCmd = new RelayCommand(() => ListHardwareConfigAsync(), () => !IsBusy);
        ListIoSystemsCmd = new RelayCommand(() => ListIoSystemsAsync(), () => !IsBusy);
    }

    public RangeObservableCollection<HardwareItem> Items { get; } = new();

    /// <summary>树形硬件目录根节点集合，供 TreeView 绑定。</summary>
    public ObservableCollection<HardwareTreeNode> TreeRoot { get; } = new();

    private HardwareTreeNode? _selectedTreeNode;
    private HardwareVersion? _selectedVersion;
    /// <summary>当前选中的树节点（仅叶子节点可操作）。</summary>
    public HardwareTreeNode? SelectedTreeNode
    {
        get => _selectedTreeNode;
        set
        {
            if (!Set(ref _selectedTreeNode, value)) return;
            // 选中叶子节点时默认取第一个固件版本；文件夹/空则清空版本与选中项。
            var ver = value?.IsLeaf == true ? value.Versions.FirstOrDefault() : null;
            _selectedVersion = ver;
            OnPropertyChanged(nameof(SelectedVersion));
            SyncSelectedItemFromVersion(value, ver);
        }
    }

    /// <summary>当前选中的固件版本（来自右侧详情面板的选择）。</summary>
    public HardwareVersion? SelectedVersion
    {
        get => _selectedVersion;
        set
        {
            if (!Set(ref _selectedVersion, value)) return;
            SyncSelectedItemFromVersion(_selectedTreeNode, value);
        }
    }

    private void SyncSelectedItemFromVersion(HardwareTreeNode? node, HardwareVersion? ver)
    {
        if (ver != null)
        {
            SelectedItem = new HardwareItem
            {
                TypeIdentifier = ver.TypeIdentifier,
                ArticleNumber = ver.ArticleNumber,
                TypeName = node?.Name ?? string.Empty,
                FirmwareVersion = ver.FirmwareVersion,
                Description = node?.Description ?? ver.Description ?? string.Empty,
            };
        }
        else
        {
            SelectedItem = null;
        }
    }

    public HardwareItem? SelectedItem
    {
        get => _selectedItem;
        set
        {
            if (!Set(ref _selectedItem, value)) return;
            // 在硬件目录中选中条目时，自动带入订货号并记住其类型标识符。
            if (value != null)
            {
                _selectedHardwareTypeIdentifier = value.TypeIdentifier;
                // value.TypeIdentifier 已是完整格式（如 OrderNumber:6ES7 211-1BE40-0XB0/V4.2），
                // 直接用作 MLFB，保证 tia_add_plc 回退分支也能提交正确的完整标识符。
                Mlfb = value.TypeIdentifier;
            }
            else
            {
                _selectedHardwareTypeIdentifier = null;
            }
            CopyCmd.RaiseCanExecuteChanged();
            AddToProjectCmd.RaiseCanExecuteChanged();
        }
    }

    public string Mlfb { get => _mlfb; set => Set(ref _mlfb, value); }
    public string PlcName { get => _plcName; set => Set(ref _plcName, value); }


    public string DeviceName
    {
        get => _deviceName;
        set => Set(ref _deviceName, value);
    }

    public string DeleteDeviceName
    {
        get => _deleteDeviceName;
        set { if (Set(ref _deleteDeviceName, value)) DeleteDeviceCmd.RaiseCanExecuteChanged(); }
    }

    public string PlugDeviceName
    {
        get => _plugDeviceName;
        set { if (Set(ref _plugDeviceName, value)) PlugModuleCmd.RaiseCanExecuteChanged(); }
    }

    public string PlugTypeIdentifier
    {
        get => _plugTypeIdentifier;
        set { if (Set(ref _plugTypeIdentifier, value)) PlugModuleCmd.RaiseCanExecuteChanged(); }
    }

    public string PlugModuleName { get => _plugModuleName; set => Set(ref _plugModuleName, value); }
    public string PlugPositionText { get => _plugPositionText; set => Set(ref _plugPositionText, value); }

    public string SubnetName { get => _subnetName; set => Set(ref _subnetName, value); }
    public string SubnetType { get => _subnetType; set => Set(ref _subnetType, value); }

    public string SubnetsResult
    {
        get => _subnetsResult;
        set => Set(ref _subnetsResult, value);
    }

    public string InterfaceDeviceName
    {
        get => _interfaceDeviceName;
        set { if (Set(ref _interfaceDeviceName, value)) SetInterfaceCmd.RaiseCanExecuteChanged(); }
    }

    public string InterfaceMode { get => _interfaceMode; set => Set(ref _interfaceMode, value); }

    public string Filter
    {
        get => _filter;
        set => Set(ref _filter, value);
    }

    public string StatusText
    {
        get => _statusText;
        set => Set(ref _statusText, value);
    }

    /// <summary>当前项目中的设备列表（PLC 名称 + CPU 型号），在硬件配置页展示。</summary>
    public ObservableCollection<string> Devices => _devices;

    /// <summary>硬件配置页中选中的设备。</summary>
    public string? SelectedDevice
    {
        get => _selectedDevice;
        set
        {
            if (!Set(ref _selectedDevice, value)) return;
            SelectPlcCmd.RaiseCanExecuteChanged();
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (!Set(ref _isBusy, value)) return;
            SearchCmd.RaiseCanExecuteChanged();
            ShowAllCmd.RaiseCanExecuteChanged();
            ListDevicesCmd.RaiseCanExecuteChanged();
            SelectPlcCmd.RaiseCanExecuteChanged();
            AddToProjectCmd.RaiseCanExecuteChanged();
            DeleteDeviceCmd.RaiseCanExecuteChanged();
            PlugModuleCmd.RaiseCanExecuteChanged();
            CreateSubnetCmd.RaiseCanExecuteChanged();
            ListSubnetsCmd.RaiseCanExecuteChanged();
            SetInterfaceCmd.RaiseCanExecuteChanged();
            ListHwConfigCmd.RaiseCanExecuteChanged();
            ListIoSystemsCmd.RaiseCanExecuteChanged();
        }
    }

    public RelayCommand SearchCmd { get; }
    public RelayCommand ShowAllCmd { get; }
    public RelayCommand ListDevicesCmd { get; }
    public RelayCommand SelectPlcCmd { get; }
    public RelayCommand OpenAddPlcCmd { get; }
    public RelayCommand OpenNetworkCmd { get; }
    public RelayCommand CopyCmd { get; }
    public RelayCommand AddToProjectCmd { get; }
    public RelayCommand DeleteDeviceCmd { get; }
    public RelayCommand PlugModuleCmd { get; }
    public RelayCommand CreateSubnetCmd { get; }
    public RelayCommand ListSubnetsCmd { get; }
    public RelayCommand SetInterfaceCmd { get; }
    public RelayCommand ListHwConfigCmd { get; }
    public RelayCommand ListIoSystemsCmd { get; }


    private async Task SearchAsync(bool all)
    {
        if (IsBusy) return;
        IsBusy = true;
        // 先清空旧数据，避免失败时 TreeView 仍显示上次结果。
        Items.Clear();
        TreeRoot.Clear();
        try
        {
            string f = all ? string.Empty : (Filter?.Trim() ?? string.Empty);
            var (text, isError) = await _main.RunAsync("tia_search_hardware",
                new() { ["filter"] = (object?)f },
                all ? "列出全部硬件目录" : "搜索硬件: " + (f.Length == 0 ? "(空)" : f), showBusy: false);

            if (isError)
            {
                StatusText = "搜索失败，请查看运行日志。";
                return;
            }

            int n = Parse(text, Items);
            BuildTree(Items);
            if (n == 0)
            {
                StatusText = "未找到匹配的硬件。";
            }
            else if (n >= MaxItems)
            {
                StatusText = $"结果较多，已截断显示前 {MaxItems} 条（共 {n}+）。建议用关键字进一步筛选。";
            }
            else
            {
                StatusText = $"共 {n} 条结果。展开节点查看，选中叶子节点后可复制订货号或添加到项目。";
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool _refreshingDevices;
    /// <summary>列出当前项目中的设备，并在设备名称后追加 CPU 型号（如 "PLC_1 (CPU 1511-1 PN)"）。</summary>
    public async Task RefreshDevicesAsync()
    {
        if (_refreshingDevices) return; // 防并发重入导致 _devices 在填充中途被清空
        _refreshingDevices = true;
        try
        {
            var (text, err) = await _main.RunAsync("tia_refresh_devices", new(), "列出设备", showBusy: false);
            _devices.Clear();
            if (err) return;
            foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
            {
                var s = raw.Trim();
                if (!s.StartsWith("- ")) continue;
                var name = s.Substring(2);
                int idx = name.IndexOf("  [");
                if (idx >= 0)
                {
                    var plcName = name.Substring(0, idx).Trim();
                    var model = name.Substring(idx + 3).Trim();
                    if (model.EndsWith("]")) model = model.Substring(0, model.Length - 1).Trim();
                    name = string.IsNullOrEmpty(model) ? plcName : $"{plcName} [{model}]";
                }
                if (!string.IsNullOrEmpty(name)) _devices.Add(name);
            }
            if (_devices.Count == 0)
                _main.AppendLog("   （项目为空，请先添加 PLC）");
        }
        finally { _refreshingDevices = false; }
    }

    private async Task SelectPlcAsync()
    {
        if (string.IsNullOrWhiteSpace(SelectedDevice)) { _main.Notify.Warning("请先在列表中选择设备"); return; }
        // 选中项显示格式为 "PLCName [CPU Model]"，但 tia_select_plc 只需要 PLCName。
        var deviceName = SelectedDevice.Split('[')[0].Trim();
        IsBusy = true;
        try
        {
            _main.Notify.Info("正在选择 PLC：" + deviceName + "，TIA Portal 响应较慢，请稍候…");
            var (text, err) = await _main.RunAsync("tia_select_plc",
                new() { ["deviceName"] = deviceName }, "选择 PLC " + deviceName, showBusy: false);
            if (!err)
            {
                _main.SelectedPlc = deviceName;
                _main.Notify.Success("已选中 PLC：" + deviceName);
            }
            else
            {
                _main.Notify.Warning("选择 PLC 失败：" + text);
            }
        }
        finally { IsBusy = false; }
    }

    /// <summary>与 AddPlcAsync 相同，但返回 bool 表示是否成功，供弹窗判断是否关闭。</summary>
    public async Task<bool> TryAddPlcAsync()
    {
        if (string.IsNullOrWhiteSpace(PlcName))
        { _main.AppendLog("请填写设备名称"); return false; }

        IsBusy = true;
        try
        {
            // 优先使用硬件目录选中的类型标识符（tia_add_device 直接识别），否则走手动 MLFB。
            if (!string.IsNullOrWhiteSpace(_selectedHardwareTypeIdentifier))
            {
                var (_, err) = await _main.RunAsync("tia_add_device",
                    new() { ["typeIdentifier"] = _selectedHardwareTypeIdentifier, ["name"] = PlcName },
                    "添加设备 " + PlcName, showBusy: false);
                if (!err)
                {
                    _main.SelectedPlc = PlcName;
                    await RefreshDevicesAsync();
                    _selectedHardwareTypeIdentifier = null;
                    _main.Notify.Success("已添加 PLC：" + PlcName);
                    return true;
                }
                // 失败时保留 _selectedHardwareTypeIdentifier，方便重试（改名称 / 查原因）。
                return false;
            }

            if (string.IsNullOrWhiteSpace(Mlfb))
            { _main.AppendLog("请填写 MLFB 或先在目录中选择硬件"); return false; }
            var (_, err2) = await _main.RunAsync("tia_add_plc",
                new() { ["mlfb"] = Mlfb, ["name"] = PlcName }, "添加 PLC " + PlcName, showBusy: false);
            if (!err2) { _main.SelectedPlc = PlcName; await RefreshDevicesAsync(); _main.Notify.Success("已添加 PLC：" + PlcName); return true; }
            return false;
        }
        finally { IsBusy = false; }
    }

    private void OpenAddPlc()
    {
        // 不设置 Owner：本应用主窗与子窗均为 WindowStyle=None + WindowChrome，
        // 一旦设 Owner，ShowDialog 子窗会落到主窗后面被“硬件配置”等内容遮挡（WPF z-order bug）。
        // 与其它 BaseDialog 保持一致，作为顶层模态窗口显示在最前。
        var wnd = new AddPlcWindow(this);
        _main.ShowDialogWithMask(wnd);
    }

    /// <summary>
    /// 按 CatalogPath 构建层级树。TIA 返回的 CatalogPath 使用反斜杠分隔（如
    /// "Root\控制器\SIMATIC S7-1200\CPU\CPU 1211C AC/DC/Rly\6ES7 211-1BD30-0XB0"），
    /// 型号名内部可能包含正斜杠（如 "AC/DC/Rly"），因此必须用反斜杠拆分，避免误拆型号名。
    /// 跳过 "Root" 层级，从 "控制器" 开始展示。
    /// 无 CatalogPath 时回退到按订货号前缀分组。
    /// </summary>
    private void BuildTree(IList<HardwareItem> items)
    {
        TreeRoot.Clear();

        foreach (var item in items)
        {
            if (string.IsNullOrWhiteSpace(item.CatalogPath))
            {
                // 回退：按订货号前缀分组（两层级）
                var family = GetHardwareFamily(item.ArticleNumber);
                var familyNode = TreeRoot.FirstOrDefault(n => n.Name == family);
                if (familyNode == null)
                {
                    familyNode = new HardwareTreeNode { Name = family, IsLeaf = false };
                    TreeRoot.Add(familyNode);
                }
                var fbLeaf = new HardwareTreeNode
                {
                    Name = !string.IsNullOrWhiteSpace(item.TypeName) ? item.TypeName : item.ArticleNumber,
                    FullTypeIdentifier = item.TypeIdentifier,
                    IsLeaf = true,
                    ArticleNumber = item.ArticleNumber,
                    Description = item.Description,
                };
                fbLeaf.Versions.Add(new HardwareVersion
                {
                    TypeIdentifier = item.TypeIdentifier,
                    ArticleNumber = item.ArticleNumber,
                    FirmwareVersion = item.FirmwareVersion,
                    Description = item.Description,
                });
                familyNode.Children.Add(fbLeaf);
                continue;
            }

            // TIA CatalogPath 使用反斜杠分隔层级；型号名中的 "/" 是普通字符，不要误拆。
            var segments = item.CatalogPath.Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0) continue;

            // 跳过顶层 "Root"，从 "控制器" 层级开始
            int start = 0;
            if (segments.Length >= 1 && string.Equals(segments[0].Trim(), "Root", StringComparison.OrdinalIgnoreCase))
                start = 1;
            if (start >= segments.Length) continue;

            ObservableCollection<HardwareTreeNode> current = TreeRoot;
            for (int i = start; i < segments.Length; i++)
            {
                var seg = segments[i].Trim();
                if (string.IsNullOrWhiteSpace(seg)) continue;

                bool isLast = (i == segments.Length - 1);
                var existing = current.FirstOrDefault(n => n.Name == seg);

                if (existing != null)
                {
                    // 如果已有节点是叶子，但我们要在它下面继续建路径 → 转为文件夹
                    if (existing.IsLeaf && !isLast)
                        existing.IsLeaf = false;

                    if (isLast)
                    {
                        existing.IsLeaf = true;
                        // 同一个型号可能有多条固件版本（不同 TypeIdentifier），聚合进 Versions
                        AddVersion(existing, item);
                        if (string.IsNullOrEmpty(existing.FullTypeIdentifier))
                        {
                            existing.FullTypeIdentifier = item.TypeIdentifier;
                            existing.ArticleNumber = item.ArticleNumber;
                            existing.Description = item.Description;
                        }
                    }
                    current = existing.Children;
                }
                else
                {
                    var node = new HardwareTreeNode
                    {
                        Name = seg,
                        IsLeaf = isLast,
                        FullTypeIdentifier = isLast ? item.TypeIdentifier : string.Empty,
                        ArticleNumber = isLast ? item.ArticleNumber : string.Empty,
                        Description = isLast ? item.Description : string.Empty,
                    };
                    if (isLast)
                    {
                        node.Versions.Add(new HardwareVersion
                        {
                            TypeIdentifier = item.TypeIdentifier,
                            ArticleNumber = item.ArticleNumber,
                            FirmwareVersion = item.FirmwareVersion,
                        });
                    }
                    current.Add(node);
                    current = node.Children;
                }
            }
        }
    }

    /// <summary>将一条目录结果作为固件版本加入叶子节点（按 TypeIdentifier 去重）。</summary>
    private static void AddVersion(HardwareTreeNode node, HardwareItem item)
    {
        if (node.Versions.Any(v => v.TypeIdentifier == item.TypeIdentifier))
            return;
        node.Versions.Add(new HardwareVersion
        {
            TypeIdentifier = item.TypeIdentifier,
            ArticleNumber = item.ArticleNumber,
            FirmwareVersion = item.FirmwareVersion,
            Description = item.Description,
        });
    }

    /// <summary>根据 Siemens 订货号前缀映射到产品家族名称。</summary>
    private static string GetHardwareFamily(string article)
    {
        // 格式: 6ES7 XXXX-XXXXX-0XXX
        // 去空格后取前 7 位作为判定依据
        var compact = article.Replace(" ", "");

        if (compact.StartsWith("6ES751") || compact.StartsWith("6ES752") ||
            compact.StartsWith("6ES753") || compact.StartsWith("6ES754") ||
            compact.StartsWith("6ES755") || compact.StartsWith("6ES756") ||
            compact.StartsWith("6ES757") || compact.StartsWith("6ES758"))
            return "SIMATIC S7-1500";

        if (compact.StartsWith("6ES721") || compact.StartsWith("6ES722") ||
            compact.StartsWith("6ES723") || compact.StartsWith("6ES724") ||
            compact.StartsWith("6ES725") || compact.StartsWith("6ES727") ||
            compact.StartsWith("6ES728"))
            return "SIMATIC S7-1200";

        if (compact.StartsWith("6ES7153") || compact.StartsWith("6ES7155") ||
            compact.StartsWith("6ES7157"))
            return "ET 200 (接口模块)";

        if (compact.StartsWith("6ES7131") || compact.StartsWith("6ES7132") ||
            compact.StartsWith("6ES7136") || compact.StartsWith("6ES714") ||
            compact.StartsWith("6ES716"))
            return "ET 200SP (I/O 模块)";

        if (compact.StartsWith("6ES719"))
            return "ET 200SP (附件/基座)";

        // 非 6ES7 的其他产品
        if (compact.StartsWith("6AV")) return "HMI 触摸屏";
        if (compact.StartsWith("6GK")) return "网络通信";
        if (compact.StartsWith("6EP")) return "电源 (SITOP)";
        if (compact.StartsWith("6SL") || compact.StartsWith("6SE"))
            return "驱动 (SINAMICS)";

        // 兜底：取订货号前 4 位
        return compact.Length >= 4 ? compact.Substring(0, 4) : article;
    }

    /// <summary>
    /// 解析 tia_search_hardware 返回的纯文本：
    /// 新格式（每行 "TypeName||CatalogPath||TypeIdentifier||ArticleNumber"）
    /// 旧格式兼容（每行 "- TypeIdentifier  [订货号: Article]"）
    /// </summary>
    private static int Parse(string text, RangeObservableCollection<HardwareItem> items)
    {
        if (string.IsNullOrWhiteSpace(text))
            return 0;

        // 攒到临时列表，最后一次 ReplaceAll，避免大集合（最多 MaxItems 条）逐条 Add 触发数千次通知。
        var buffer = new List<HardwareItem>(MaxItems);
        int count = 0;
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var s = raw.Trim();
            if (string.IsNullOrWhiteSpace(s) || s.StartsWith("硬件目录匹配结果"))
                continue;

            // 新格式（|| 分隔）
            if (s.Contains("||"))
            {
                if (count >= MaxItems) break;
                var parts = s.Split(new[] { "||" }, StringSplitOptions.None);
                if (parts.Length >= 4)
                {
                    buffer.Add(new HardwareItem
                    {
                        TypeName = parts[0].Trim(),
                        CatalogPath = parts[1].Trim(),
                        TypeIdentifier = parts[2].Trim(),
                        ArticleNumber = parts[3].Trim(),
                        FirmwareVersion = parts.Length >= 5 ? parts[4].Trim() : string.Empty,
                        Description = parts.Length >= 6 ? parts[5].Trim() : string.Empty,
                    });
                    count++;
                }
                continue;
            }

            // 旧格式兼容
            if (s.StartsWith("-") && s.Contains("订货号:"))
            {
                if (count >= MaxItems) break;
                int idx = s.IndexOf("[订货号:", System.StringComparison.Ordinal);
                if (idx <= 0) continue;
                var ti = s.Substring(1, idx - 1).Trim();
                var art = s.Substring(idx + "[订货号:".Length).Trim();
                if (art.EndsWith("]"))
                    art = art.Substring(0, art.Length - 1).Trim();
                buffer.Add(new HardwareItem
                {
                    TypeIdentifier = ti,
                    ArticleNumber = art,
                    TypeName = art,
                });
                count++;
            }
        }

        items.ReplaceAll(buffer);
        return count;
    }

    private void CopySelected()
    {
        if (SelectedItem == null) return;
        try
        {
            var data = new DataObject();
            data.SetText(SelectedItem.ArticleNumber);
            Clipboard.SetDataObject(data);
            _main.AppendLog("已复制订货号: " + SelectedItem.ArticleNumber);
        }
        catch
        {
            /* 剪贴板不可用时静默 */
        }
    }

    /// <summary>将当前选中的硬件目录条目作为设备添加到当前项目（调用 tia_add_device）。</summary>
    private async Task AddToProjectAsync()
    {
        if (SelectedItem == null) return;
        if (string.IsNullOrWhiteSpace(DeviceName))
        {
            StatusText = "请先填写设备名称。";
            return;
        }
        IsBusy = true;
        try
        {
            var (text, isError) = await _main.RunAsync("tia_add_device",
                new() { ["typeIdentifier"] = SelectedItem.TypeIdentifier, ["name"] = DeviceName.Trim() },
                "添加设备: " + DeviceName.Trim() + " (" + SelectedItem.ArticleNumber + ")", showBusy: false);
            StatusText = isError
                ? "添加失败：" + text
                : "已添加设备 '" + DeviceName.Trim() + "'。" + text;
            if (!isError) _main.Notify.Success("已添加设备：" + DeviceName.Trim());
            else if (text != "MCP 服务未启动") _main.Notify.Warning("添加设备失败：" + text);
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ---------------------------------------------------------------------
    // 设备 / 网络补充操作
    // ---------------------------------------------------------------------

    private async Task DeleteDeviceAsync()
    {
        if (string.IsNullOrWhiteSpace(DeleteDeviceName)) return;
        IsBusy = true;
        try
        {
            var (text, err) = await _main.RunAsync("tia_delete_device",
                new() { ["name"] = DeleteDeviceName }, "删除设备 " + DeleteDeviceName, showBusy: false);
            StatusText = text;
            if (!err) _main.Notify.Success("已删除设备：" + DeleteDeviceName);
            else if (text != "MCP 服务未启动") _main.Notify.Warning("删除设备失败：" + text);
        }
        finally { IsBusy = false; }
    }

    private async Task PlugModuleAsync()
    {
        if (string.IsNullOrWhiteSpace(PlugDeviceName) || string.IsNullOrWhiteSpace(PlugTypeIdentifier))
            return;
        IsBusy = true;
        try
        {
            int pos = int.TryParse(PlugPositionText, out var p) ? p : 0;
            var (text, err) = await _main.RunAsync("tia_plug_module",
                new()
                {
                    ["deviceName"] = PlugDeviceName,
                    ["typeIdentifier"] = PlugTypeIdentifier,
                    ["moduleName"] = PlugModuleName,
                    ["positionNumber"] = (object?)pos,
                }, "插入模块 " + PlugModuleName, showBusy: false);
            StatusText = text;
            if (!err) _main.Notify.Success("已插入模块：" + PlugModuleName);
            else if (text != "MCP 服务未启动") _main.Notify.Warning("插入模块失败：" + text);
        }
        finally { IsBusy = false; }
    }

    private async Task CreateSubnetAsync()
    {
        if (string.IsNullOrWhiteSpace(SubnetName)) return;
        IsBusy = true;
        try
        {
            var (text, err) = await _main.RunAsync("tia_create_subnet",
                new() { ["name"] = SubnetName, ["typeIdentifier"] = (object?)SubnetType ?? "" },
                "创建子网 " + SubnetName, showBusy: false);
            SubnetsResult = text;
            if (!err) _main.Notify.Success("已创建子网：" + SubnetName);
            else if (text != "MCP 服务未启动") _main.Notify.Warning("创建子网失败：" + text);
        }
        finally { IsBusy = false; }
    }

    private async Task ListSubnetsAsync()
    {
        IsBusy = true;
        try
        {
            var (text, err) = await _main.RunAsync("tia_list_subnets", new(), "列出子网", showBusy: false);
            SubnetsResult = text;
            if (!err) _main.Notify.Success("已列出子网");
            else if (text != "MCP 服务未启动") _main.Notify.Warning("列出子网失败：" + text);
        }
        finally { IsBusy = false; }
    }

    private async Task SetInterfaceAsync()
    {
        if (string.IsNullOrWhiteSpace(InterfaceDeviceName)) return;
        IsBusy = true;
        try
        {
            var (text, err) = await _main.RunAsync("tia_set_interface_mode",
                new() { ["deviceName"] = InterfaceDeviceName, ["mode"] = InterfaceMode },
                "设置接口模式 " + InterfaceMode);
            StatusText = text;
            if (!err) _main.Notify.Success("已设置接口模式：" + InterfaceMode);
            else if (text != "MCP 服务未启动") _main.Notify.Warning("设置接口模式失败：" + text);
        }
        finally { IsBusy = false; }
    }

    private async Task ListHardwareConfigAsync()
    {
        IsBusy = true;
        try
        {
            var (text, err) = await _main.RunAsync("tia_list_hardware_config", new(), "列出硬件配置", showBusy: false);
            StatusText = text;
            if (!err) _main.Notify.Success("已列出硬件配置");
            else if (text != "MCP 服务未启动") _main.Notify.Warning("列出硬件配置失败：" + text);
        }
        finally { IsBusy = false; }
    }

    private async Task ListIoSystemsAsync()
    {
        IsBusy = true;
        try
        {
            var (text, err) = await _main.RunAsync("tia_list_io_systems", new(), "列出网络与 IO 系统", showBusy: false);
            SubnetsResult = text;
            if (!err) _main.Notify.Success("已列出网络与 IO 系统");
            else if (text != "MCP 服务未启动") _main.Notify.Warning("列出网络与 IO 系统失败：" + text);
        }
        finally { IsBusy = false; }
    }
}

/// <summary>硬件目录中的一条记录：类型名 + 目录路径 + 类型标识符 + 订货号 + 固件版本 + 说明。</summary>
public sealed class HardwareItem
{
    public string TypeName { get; set; } = string.Empty;
    public string CatalogPath { get; set; } = string.Empty;
    public string TypeIdentifier { get; set; } = string.Empty;
    public string ArticleNumber { get; set; } = string.Empty;
    public string FirmwareVersion { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
}

/// <summary>叶子节点的一个可选固件版本（同一型号可能有多条，对应不同的 TypeIdentifier）。</summary>
public sealed class HardwareVersion
{
    public string TypeIdentifier { get; set; } = string.Empty;
    public string ArticleNumber { get; set; } = string.Empty;
    public string FirmwareVersion { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
}

/// <summary>硬件目录树节点（可分组，可叶子）。叶子节点聚合该型号的全部固件版本到 Versions。</summary>
public sealed class HardwareTreeNode : ViewModelBase
{
    public string Name { get; set; } = string.Empty;
    public string FullTypeIdentifier { get; set; } = string.Empty;
    public bool IsLeaf { get; set; }
    public string ArticleNumber { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public ObservableCollection<HardwareTreeNode> Children { get; } = new();
    /// <summary>叶子节点拥有的可选固件版本列表（为空表示未聚合到版本信息）。</summary>
    public ObservableCollection<HardwareVersion> Versions { get; } = new();
}
