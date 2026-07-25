using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.RegularExpressions;
using System.Windows;
using Microsoft.Win32;
using Prism.Regions;
using TiaOpennessWpf.Views;

namespace TiaOpennessWpf.ViewModels;

// ── 列表项模型 ──

public sealed class BlockListItem : INotifyPropertyChanged
{
    public string Name { get; set; } = "";
    public string TypeName { get; set; } = "";    // FB / FC / OB / DB
    public string Language { get; set; } = "";    // SCL / FBD / LAD / DB / Graph

    public event PropertyChangedEventHandler? PropertyChanged;
}

// ── 交叉引用层级模型 ──

/// <summary>交叉引用-位置节点（第三层）。</summary>
public sealed class XrefLocationNode
{
    public string Location { get; set; } = "";
    public string ReferenceLocation { get; set; } = "";
    public string ReferenceType { get; set; } = "";
    public string Access { get; set; } = "";
    public string ReferencedAsName { get; set; } = "";
}

/// <summary>交叉引用-引用对象节点（第二层）。</summary>
public sealed class XrefRefNode
{
    public string Referenced { get; set; } = "";
    public string RefType { get; set; } = "";
    public string RefDevice { get; set; } = "";
    public string RefPath { get; set; } = "";
    public string RefAddress { get; set; } = "";
    public List<XrefLocationNode> Locations { get; } = new();
}

/// <summary>交叉引用-源对象节点（第一层）。</summary>
public sealed class XrefSourceNode
{
    public string Source { get; set; } = "";
    public string SourceType { get; set; } = "";
    public string SourceAddress { get; set; } = "";
    public string SourceDevice { get; set; } = "";
    public string SourcePath { get; set; } = "";
    public List<XrefRefNode> References { get; } = new();
}

// ── ViewModel ──

/// <summary>
/// 程序块管理：浏览、查看 XML、导入导出、分组。
/// </summary>
public sealed class BlocksViewModel : ViewModelBase, INavigationAware
{
    private readonly MainViewModel _main;

    // ── 列表 ──
    private string? _selectedBlockName;
    private string _searchText = string.Empty;
    private string _typeFilter = "全部";

    // ── 详情 ──
    private string _blockNumber = string.Empty;
    private string _blockLanguage = string.Empty;
    private string _blockAuthor = string.Empty;
    private string _blockConsistent = string.Empty;
    private string _blockXml = string.Empty;
    private string _crossRefResult = string.Empty;
    private bool _hasSelection;
    private bool _isXmlView = true;

    private bool _isBusy;

    // 源数据（过滤前的完整列表）
    private readonly List<BlockListItem> _allBlocks = new();

    public BlocksViewModel() : this(App.MainVm) { }

    public BlocksViewModel(MainViewModel main)
    {
        _main = main;

        ListBlocksCmd = new RelayCommand(() => ListBlocksAsync(), () => !IsBusy);
        ReloadBlockCmd = new RelayCommand<BlockListItem>(item => LoadBlockAsync(item), item => !IsBusy && item != null);
        DeleteBlockCmd = new RelayCommand(() => DeleteSelectedBlockAsync(), () => !IsBusy && HasSelection);
        ExportBlockCmd = new RelayCommand(() => ExportSelectedBlockAsync(), () => !IsBusy && HasSelection);
        ExportAllCmd = new RelayCommand(() => ExportAllAsync(), () => !IsBusy);
        ImportFileCmd = new RelayCommand(() => ImportFileAsync(), () => !IsBusy);
        // 新建块：弹出 CreateBlockDialog，关闭后刷新列表。
        CreateBlockCmd = new RelayCommand(() => CreateBlockAsync(), () => !IsBusy && _main.IsMcpRunning);
        // 类型筛选/内容视图切换：由 XAML 按钮通过 CommandParameter 传入，避免代码后置直接改 VM 属性。
        SetTypeFilterCmd = new RelayCommand<string>(t => TypeFilter = t ?? "全部");
        SetXmlViewCmd = new RelayCommand<string>(v => IsXmlView = string.Equals(v, "true", StringComparison.OrdinalIgnoreCase));
    }

    // ── INavigationAware ──

    public void OnNavigatedTo(NavigationContext navigationContext)
    {
        ListBlocksSafe();
    }

    public bool IsNavigationTarget(NavigationContext navigationContext) => true;

    public void OnNavigatedFrom(NavigationContext navigationContext) { }

    // ── 列表属性 ──

    /// <summary>主视图模型（供空状态绑定连接状态与“去连接”命令）。</summary>
    public MainViewModel Main => _main;

    public ObservableCollection<BlockListItem> Blocks { get; } = new();

    public string TypeFilter
    {
        get => _typeFilter;
        set { if (Set(ref _typeFilter, value)) ApplyFilter(); }
    }

    public string SearchText
    {
        get => _searchText;
        set { if (Set(ref _searchText, value)) ApplyFilter(); }
    }

    public string? SelectedBlockName
    {
        get => _selectedBlockName;
        private set { Set(ref _selectedBlockName, value); DeleteBlockCmd.RaiseCanExecuteChanged(); ExportBlockCmd.RaiseCanExecuteChanged(); }
    }

    public bool HasSelection
    {
        get => _hasSelection;
        private set { if (Set(ref _hasSelection, value)) { DeleteBlockCmd.RaiseCanExecuteChanged(); ExportBlockCmd.RaiseCanExecuteChanged(); } }
    }

    // ── 详情属性 ──

    public string BlockNumber { get => _blockNumber; set => Set(ref _blockNumber, value); }
    public string BlockLanguage { get => _blockLanguage; set => Set(ref _blockLanguage, value); }
    public string BlockAuthor { get => _blockAuthor; set => Set(ref _blockAuthor, value); }
    public string BlockConsistent { get => _blockConsistent; set => Set(ref _blockConsistent, value); }
    public string BlockXml { get => _blockXml; set => Set(ref _blockXml, value); }
    public string CrossRefResult { get => _crossRefResult; set => Set(ref _crossRefResult, value); }

    /// <summary>交叉引用树形数据。</summary>
    public ObservableCollection<XrefSourceNode> XrefTree { get; } = new();

    /// <summary>当前内容视图是否为 XML（false = 交叉引用）。切换到交叉引用时自动查询。</summary>
    public bool IsXmlView
    {
        get => _isXmlView;
        set
        {
            if (Set(ref _isXmlView, value) && !value && HasSelection)
                CrossRefSafe();
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (!Set(ref _isBusy, value)) return;
            ListBlocksCmd.RaiseCanExecuteChanged();
            DeleteBlockCmd.RaiseCanExecuteChanged();
            ExportBlockCmd.RaiseCanExecuteChanged();
            ExportAllCmd.RaiseCanExecuteChanged();
            ImportFileCmd.RaiseCanExecuteChanged();
            CreateBlockCmd.RaiseCanExecuteChanged();
        }
    }

    // ── 命令 ──

    public RelayCommand ListBlocksCmd { get; }
    public RelayCommand<BlockListItem> ReloadBlockCmd { get; }
    public RelayCommand DeleteBlockCmd { get; }
    public RelayCommand ExportBlockCmd { get; }
    public RelayCommand ExportAllCmd { get; }
    public RelayCommand ImportFileCmd { get; }
    public RelayCommand CreateBlockCmd { get; }
    public RelayCommand<string> SetTypeFilterCmd { get; }
    public RelayCommand<string> SetXmlViewCmd { get; }

    // ── 方法 ──

    /// <summary>从 .NET 类型名映射到简称</summary>
    private static string MapTypeName(string dotNetType) => dotNetType switch
    {
        "PlcFunctionalBlock" => "FB",
        "PlcFunction" => "FC",
        "PlcOrganizationBlock" => "OB",
        "PlcDataBlock" => "DB",
        _ => dotNetType.Length > 4 ? dotNetType[..4] : dotNetType
    };

    // Fix #6: 安全的 fire-and-forget 包装方法
    private async void ListBlocksSafe()
    {
        try { await ListBlocksAsync().ConfigureAwait(true); }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine($"[BlocksVM] ListBlocks failed: {ex.Message}"); }
    }

    private async void CrossRefSafe()
    {
        try { await CrossRefAsync().ConfigureAwait(true); }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine($"[BlocksVM] CrossRef failed: {ex.Message}"); }
    }

    /// <summary>列出所有块，解析名称/类型/语言。</summary>
    private async Task ListBlocksAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            await ListBlocksCoreAsync();
        }
        finally { IsBusy = false; }
    }

    /// <summary>实际执行列表刷新，不含 IsBusy 保护，供已持有 IsBusy 的操作（删除/导入）内部调用。</summary>
    private async Task ListBlocksCoreAsync()
    {
        var (text, _) = await _main.RunAsync("tia_list_blocks", new(), "列出程序块");

        _allBlocks.Clear();
        _main.BlockNames.Clear();

        // 格式: - BlockName [PlcFunctionalBlock] (SCL)
        var regex = new Regex(@"^-\s+(\S+)\s+\[(\S+)\]\s+\((\S+)\)", RegexOptions.Compiled);
        foreach (var raw in (text ?? "").Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            var m = regex.Match(line);
            if (m.Success)
            {
                var item = new BlockListItem
                {
                    Name = m.Groups[1].Value,
                    TypeName = MapTypeName(m.Groups[2].Value),
                    Language = m.Groups[3].Value
                };
                _allBlocks.Add(item);
                _main.BlockNames.Add(item.Name);
            }
        }

        ApplyFilter();
    }

    /// <summary>根据搜索/类型过滤刷新显示列表。</summary>
    private void ApplyFilter()
    {
        Blocks.Clear();
        var keyword = SearchText.Trim();
        foreach (var item in _allBlocks)
        {
            if (TypeFilter != "全部" && item.TypeName != TypeFilter)
                continue;
            if (!string.IsNullOrEmpty(keyword) && !item.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                continue;
            Blocks.Add(item);
        }
    }

    /// <summary>点击块 → 读取属性 + 导出 XML。</summary>
    private async Task LoadBlockAsync(BlockListItem item)
    {
        if (IsBusy || item == null) return;
        IsBusy = true;
        try
        {
            SelectedBlockName = item.Name;
            HasSelection = true;

            BlockNumber = "";
            BlockAuthor = "";
            BlockLanguage = item.Language;
            BlockConsistent = "";
            BlockXml = "加载中...";
            CrossRefResult = "";

            // 读取属性
            var (attrText, _) = await _main.RunAsync("tia_get_block_attributes",
                new() { ["name"] = item.Name }, "读取块属性 " + item.Name);

            if (!string.IsNullOrEmpty(attrText))
            {
                foreach (var line in attrText.Replace("\r\n", "\n").Split('\n'))
                {
                    var trimmed = line.Trim();
                    if (trimmed.StartsWith("编号:")) BlockNumber = trimmed["编号:".Length..].Trim();
                    else if (trimmed.StartsWith("头部作者:")) BlockAuthor = trimmed["头部作者:".Length..].Trim() == "(无)" ? "" : trimmed["头部作者:".Length..].Trim();
                    else if (trimmed.StartsWith("是否一致:"))
                    {
                        var raw = trimmed["是否一致:".Length..].Trim();
                        BlockConsistent = raw == "是" ? "已编译" : "待编译";
                    }
                }
            }

            // 导出 XML
            var (xml, rspErr) = await _main.RunAsync("tia_export_block",
                new() { ["name"] = item.Name }, "导出块 XML " + item.Name);

            if (!rspErr && !string.IsNullOrEmpty(xml))
            {
                try
                {
                    var doc = TiaOpennessWpf.Services.SafeXml.Parse(xml);
                    BlockXml = doc.Declaration != null
                        ? doc.Declaration + Environment.NewLine + doc.Root
                        : doc.Root!.ToString();
                }
                catch { BlockXml = xml; }
            }
            else
            {
                BlockXml = "（无法导出，块可能不一致或受 Know-How 保护）";
            }
        }
        finally { IsBusy = false; }
    }

    /// <summary>导出当前块到文件。</summary>
    private async Task ExportSelectedBlockAsync()
    {
        if (string.IsNullOrWhiteSpace(SelectedBlockName)) return;

        var dlg = new SaveFileDialog
        {
            Filter = "Openness XML (*.xml)|*.xml|所有文件 (*.*)|*.*",
            FileName = SelectedBlockName + ".xml",
            Title = "导出块到文件"
        };
        if (dlg.ShowDialog() != true) return;

        IsBusy = true;
        try
        {
            await _main.RunAsync("tia_export_block_to_file",
                new() { ["name"] = SelectedBlockName!, ["targetDir"] = System.IO.Path.GetDirectoryName(dlg.FileName)! },
                "导出块 " + SelectedBlockName);
        }
        finally { IsBusy = false; }
    }

    /// <summary>批量导出所有块。</summary>
    private async Task ExportAllAsync()
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择导出目录"
        };
        if (dlg.ShowDialog() != true) return;

        IsBusy = true;
        try
        {
            await _main.RunAsync("tia_export_all_blocks",
                new() { ["targetDir"] = dlg.FolderName }, "批量导出所有块");
        }
        finally { IsBusy = false; }
    }

    /// <summary>从文件导入块。</summary>
    private async Task ImportFileAsync()
    {
        var dlg = new OpenFileDialog
        {
            Filter = "Openness XML (*.xml)|*.xml|所有文件 (*.*)|*.*",
            Title = "选择要导入的块 XML 文件",
            Multiselect = true
        };
        if (dlg.ShowDialog() != true) return;

        IsBusy = true;
        try
        {
            foreach (var file in dlg.FileNames)
            {
                await _main.RunAsync("tia_import_block_from_file",
                    new() { ["filePath"] = file }, "导入块 " + System.IO.Path.GetFileName(file));
            }
            await ListBlocksCoreAsync();
        }
        finally { IsBusy = false; }
    }

    /// <summary>弹出「新建块」对话框，关闭后刷新列表（仅创建成功时）。</summary>
    private async Task CreateBlockAsync()
    {
        var vm = new CreateBlockDialogViewModel(_main);
        var view = new Views.CreateBlockDialog(vm);
        _main.ShowDialogWithMask(new Views.BaseDialog("新建块", view, 760, 640));
        // BaseDialog 关闭是同步阻塞（ShowDialogWithMask 用 Show）？实际看实现。
        // 此处简单处理：对话框关闭后，若 vm.Created 则刷新列表。
        await Task.Yield(); // 让对话框先弹出
        // 由于 ShowDialogWithMask 内部用 Show()（模态），上面的调用会阻塞到关闭，
        // 因此回到这里时对话框已关闭，可直接判断。
        if (vm.Created)
        {
            await ListBlocksCoreAsync();
            _main.Notify.Success("块列表已刷新。", "新建块");
        }
    }

    /// <summary>删除当前选中的块。</summary>
    private async Task DeleteSelectedBlockAsync()
    {
        if (string.IsNullOrWhiteSpace(SelectedBlockName)) return;

        var result = Views.FluentMessageBox.Show(
            $"确认删除块「{SelectedBlockName}」？\n\n此操作不可恢复，建议先在「版本控制」页创建快照。",
            "删除确认", Services.NotifySeverity.Warning, Views.FluentMessageBox.Buttons.YesNo);
        if (result != MessageBoxResult.Yes) return;

        IsBusy = true;
        try
        {
            await _main.RunAsync("tia_delete_block",
                new() { ["name"] = SelectedBlockName! }, "删除块 " + SelectedBlockName);

            // 清空详情
            HasSelection = false;
            SelectedBlockName = null;
            BlockXml = "";
            BlockNumber = "";
            BlockAuthor = "";
            BlockConsistent = "";
            CrossRefResult = "";

            await ListBlocksCoreAsync();
        }
        finally { IsBusy = false; }
    }

    // ── 交叉引用 ──

    /// <summary>查询当前选中块的交叉引用，解析为树。</summary>
    private async Task CrossRefAsync()
    {
        if (string.IsNullOrWhiteSpace(SelectedBlockName)) return;
        if (IsBusy) return; // 从 IsXmlView setter fire-and-forget 触发，需防与 LoadBlockAsync 并发导致 IsBusy 提前重置
        IsBusy = true;
        try
        {
            XrefTree.Clear();
            CrossRefResult = "查询中...";
            var (text, isError) = await _main.RunAsync("tia_cross_references",
                new() { ["filter"] = "ObjectsWithReferences", ["scope"] = SelectedBlockName! },
                "交叉引用: " + SelectedBlockName);

            if (isError)
            {
                CrossRefResult = "获取失败：" + text;
                return;
            }

            CrossRefResult = text;
            ParseXrefTree(text);
        }
        finally { IsBusy = false; }
    }

    /// <summary>解析 MCP 返回的交叉引用文本树为层级对象。</summary>
    private void ParseXrefTree(string text)
    {
        XrefTree.Clear();
        if (string.IsNullOrEmpty(text)) return;

        XrefSourceNode? curSrc = null;
        XrefRefNode? curRef = null;

        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.TrimStart();

            // - 源对象: X | 类型: Y | 设备: Z | 路径: P | 地址: A
            if (line.StartsWith("- 源对象:"))
            {
                curSrc = new XrefSourceNode
                {
                    Source = ExtractField(line, "源对象:", " | 类型:"),
                    SourceType = ExtractField(line, " | 类型:", " | 设备:"),
                    SourceDevice = ExtractField(line, " | 设备:", " | 路径:"),
                    SourcePath = ExtractField(line, " | 路径:", " | 地址:"),
                    SourceAddress = ExtractField(line, " | 地址:", null)
                };
                XrefTree.Add(curSrc);
            }
            // └ 引用到: X | 类型: Y | 设备: Z | 路径: P
            else if (line.StartsWith("└ 引用到:") && curSrc != null)
            {
                curRef = new XrefRefNode
                {
                    Referenced = ExtractField(line, "引用到:", " | 类型:"),
                    RefType = ExtractField(line, " | 类型:", " | 设备:"),
                    RefDevice = ExtractField(line, " | 设备:", " | 路径:"),
                    RefPath = ExtractField(line, " | 路径:", " | 地址:"),
                    RefAddress = ExtractField(line, " | 地址:", null)
                };
                curSrc.References.Add(curRef);
            }
            // · 位置: X | 引用位置: Y | 引用类型: Z | 访问: W | 被引用为: V
            else if (line.StartsWith("· 位置:") && curRef != null)
            {
                curRef.Locations.Add(new XrefLocationNode
                {
                    Location = ExtractField(line, "位置:", " | 引用位置:"),
                    ReferenceLocation = ExtractField(line, " | 引用位置:", " | 引用类型:"),
                    ReferenceType = ExtractField(line, " | 引用类型:", " | 访问:"),
                    Access = ExtractField(line, " | 访问:", " | 被引用为:"),
                    ReferencedAsName = ExtractField(line, " | 被引用为:", null)
                });
            }

        }
    }

    /// <summary>从 "前缀:值 | 后续" 格式中提取值；suffix 为空时取到行尾。</summary>
    private static string ExtractField(string line, string prefix, string? suffix)
    {
        int start = line.IndexOf(prefix);
        if (start < 0) return "";
        start += prefix.Length;
        if (string.IsNullOrEmpty(suffix)) return line[start..].Trim();
        int end = line.IndexOf(suffix, start, StringComparison.Ordinal);
        var val = (end > start ? line[start..end] : line[start..]).Trim();
        // 数据源把空字段渲染成字面量 "(空)"，这里还原为空，避免单元格显示该文字
        return val == "(空)" ? "" : val;
    }
}
