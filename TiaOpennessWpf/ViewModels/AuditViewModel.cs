using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Win32;
using TiaOpennessWpf.Services;
using TiaOpennessWpf.Views;

namespace TiaOpennessWpf.ViewModels;

/// <summary>
/// 项目审计页视图模型：未使用块检测、地址冲突、重名变量、交叉引用搜索。
/// 全部要求已连接 TIA Portal 项目（MCP），数据均从「当前活项目」实时拉取/导出，
/// 以保证审计基于项目当前版本（避免离线快照滞后导致漏报刚改的变量或块）。
/// </summary>
public sealed class AuditViewModel : ViewModelBase, Prism.Regions.INavigationAware
{
    private string _statusText = "请先连接 TIA Portal 项目（右下角启动 MCP 并打开项目）。审计将基于当前活项目实时分析，以保证版本一致。";
    private bool _isBusy;
    private AuditResult? _unusedBlocks;
    private AuditResult? _addrConflicts;
    private AuditResult? _dupNames;
    private string _searchSymbol = "";
    private CrossReferenceEntry? _selectedXref;

    // 结果筛选（全部 / 错误 / 警告）
    private string _filter = "All";
    private readonly ObservableCollection<AuditItem> _filteredUnused = new();
    private readonly ObservableCollection<AuditItem> _filteredAddr = new();
    private readonly ObservableCollection<AuditItem> _filteredDup = new();

    // 实时导出的块目录缓存（未使用块分析与交叉引用复用，避免重复导出）
    private string? _lastBlocksDir;

    public AuditViewModel() : this(App.MainVm) { }

    public AuditViewModel(MainViewModel main)
    {
        _main = main;
        ScanCmd = new RelayCommand(ScanAsync, () => !IsBusy && _main.IsMcpRunning);
        SearchXrefCmd = new RelayCommand(SearchXrefAsync, () => !IsBusy && _main.IsMcpRunning);
        SetFilterCmd = new RelayCommand<object>(SetFilter);

        _main.PropertyChanged += OnMainPropertyChanged;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _main.PropertyChanged -= OnMainPropertyChanged;
            TryCleanupBlocksDir();
        }
        base.Dispose(disposing);
    }

    /// <summary>删除上次导出的临时块目录（如果存在），避免 %TEMP% 堆积。</summary>
    private void TryCleanupBlocksDir()
    {
        if (string.IsNullOrEmpty(_lastBlocksDir)) return;
        try { if (Directory.Exists(_lastBlocksDir)) Directory.Delete(_lastBlocksDir, true); }
        catch { /* 清理失败可忽略 */ }
        _lastBlocksDir = null;
    }

    // ── INavigationAware：作为导航单例复用（IsNavigationTarget=true），
    //    避免每次导航 new 新实例叠加订阅 _main.PropertyChanged 造成累积泄漏。 ──

    public void OnNavigatedTo(Prism.Regions.NavigationContext navigationContext) { }
    public bool IsNavigationTarget(Prism.Regions.NavigationContext navigationContext) => true;
    public void OnNavigatedFrom(Prism.Regions.NavigationContext navigationContext) => TryCleanupBlocksDir();

    private readonly MainViewModel _main;

    // ── 属性 ──

    public string StatusText { get => _statusText; set => Set(ref _statusText, value); }
    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (!Set(ref _isBusy, value)) return;
            // ScanCmd/SearchXrefCmd 的可用性依赖 !IsBusy，变化时需同步刷新。
            ScanCmd.RaiseCanExecuteChanged();
            SearchXrefCmd.RaiseCanExecuteChanged();
        }
    }
    public string SearchSymbol { get => _searchSymbol; set => Set(ref _searchSymbol, value); }

    public AuditResult? UnusedBlocks { get => _unusedBlocks; set => Set(ref _unusedBlocks, value); }
    public AuditResult? AddrConflicts { get => _addrConflicts; set => Set(ref _addrConflicts, value); }
    public AuditResult? DupNames { get => _dupNames; set => Set(ref _dupNames, value); }

    public ObservableCollection<CrossReferenceEntry> XrefResults { get; } = new();
    public CrossReferenceEntry? SelectedXref { get => _selectedXref; set => Set(ref _selectedXref, value); }

    /// <summary>MCP 是否已连接（所有审计的前提）。</summary>
    public bool IsMcpConnected => _main.IsMcpRunning;

    /// <summary>未连 MCP 时显示引导提示（要求先连接项目）。</summary>
    public bool ShowMcpHint => !_main.IsMcpRunning;

    // ── 筛选（全部 / 错误 / 警告）──
    public string Filter { get => _filter; private set { if (Set(ref _filter, value)) RefreshFiltered(); } }

    public ObservableCollection<AuditItem> FilteredUnused => _filteredUnused;
    public ObservableCollection<AuditItem> FilteredAddr => _filteredAddr;
    public ObservableCollection<AuditItem> FilteredDup => _filteredDup;

    /// <summary>当前筛选下，该类别被筛空（但原始确实有问题）时显示提示。</summary>
    public bool ShowNoMatchUnused => Filter != "All" && (_unusedBlocks?.HasIssues ?? false) && _filteredUnused.Count == 0;
    public bool ShowNoMatchAddr => Filter != "All" && (_addrConflicts?.HasIssues ?? false) && _filteredAddr.Count == 0;
    public bool ShowNoMatchDup => Filter != "All" && (_dupNames?.HasIssues ?? false) && _filteredDup.Count == 0;

    // ── 命令 ──

    public RelayCommand ScanCmd { get; }
    public RelayCommand SearchXrefCmd { get; }
    public RelayCommand<object> SetFilterCmd { get; }

    // ── 状态联动 ──

    private void OnMainPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsMcpRunning))
        {
            OnPropertyChanged(nameof(IsMcpConnected));
            OnPropertyChanged(nameof(ShowMcpHint));
            ScanCmd.RaiseCanExecuteChanged();
            SearchXrefCmd.RaiseCanExecuteChanged();

            if (!_main.IsMcpRunning)
            {
                // 断开：清空结果，避免展示过期项目的数据
                UnusedBlocks = null;
                AddrConflicts = null;
                DupNames = null;
                XrefResults.Clear();
                TryCleanupBlocksDir();
                RefreshFiltered();
                StatusText = "连接已断开。请重新连接 TIA Portal 项目后再审计，以保证基于当前项目版本。";
            }
        }
    }

    // ── 实时拉取辅助 ──

    /// <summary>从当前连接项目实时拉取所有变量表（含变量）。</summary>
    private async Task<List<TagTableData>> LoadAllTagTablesAsync()
    {
        var tables = new List<TagTableData>();
        var (tText, tErr) = await _main.RunAsync("tia_list_tag_tables", new(), "读取变量表列表");
        if (tErr) { StatusText = "读取变量表列表失败: " + tText; return tables; }
        foreach (var name in DocExportService.ParseTagTableNames(tText))
        {
            var (tagsText, e2) = await _main.RunAsync("tia_list_tags",
                new() { ["tableName"] = name }, "读取变量表 " + name);
            if (!e2) tables.Add(DocExportService.ParseTagsList(tagsText, name));
        }
        return tables;
    }

    /// <summary>把当前项目全部块实时导出到临时目录，供未使用块/交叉引用分析。</summary>
    private async Task<string?> ExportBlocksToTempAsync()
    {
        // 先清理上一次导出目录，避免多次扫描累积临时目录。
        TryCleanupBlocksDir();
        var tmp = Path.Combine(Path.GetTempPath(), "tia_audit_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        var (_, err) = await _main.RunAsync("tia_export_all_blocks",
            new() { ["targetDir"] = tmp }, "导出全部块");
        if (err) return null;
        _lastBlocksDir = tmp;
        return tmp;
    }

    // ── 命令实现 ──

    private async Task ScanAsync()
    {
        if (!_main.IsMcpRunning)
        {
            StatusText = "请先连接 TIA Portal 项目后再审计，以保证基于当前项目版本。";
            return;
        }

        IsBusy = true;
        try
        {
            StatusText = "正在从当前项目拉取变量表…";
            var tables = await LoadAllTagTablesAsync();
            AddrConflicts = AuditService.FindAddressConflicts(tables);
            DupNames = AuditService.FindDuplicateNames(tables);

            StatusText = "正在从当前项目导出块用于未使用块分析…";
            var blocksDir = await ExportBlocksToTempAsync();
            UnusedBlocks = blocksDir != null
                ? AuditService.FindUnusedBlocks(blocksDir)
                : new AuditResult { Category = "未使用块", Summary = "块导出失败，已跳过未使用块检测" };

            var total = (UnusedBlocks?.Items.Count ?? 0)
                + (AddrConflicts?.Items.Count ?? 0)
                + (DupNames?.Items.Count ?? 0);
            StatusText = $"审计完成（基于当前项目）: {total} 个问题"
                + $"（未使用块 {UnusedBlocks?.Items.Count ?? 0}"
                + $" / 地址冲突 {AddrConflicts?.Items.Count ?? 0}"
                + $" / 重名 {DupNames?.Items.Count ?? 0}）";
            RefreshFiltered();
            _main.Notify.Success("项目审计完成（基于当前连接项目）", "审计完成");
        }
        catch (Exception ex)
        {
            StatusText = "审计失败: " + MainViewModel.FriendlyExceptionMessage(ex);
            _main.Notify.Error(MainViewModel.FriendlyExceptionMessage(ex), "审计失败");
        }
        finally { IsBusy = false; }
    }

    private async Task SearchXrefAsync()
    {
        if (!_main.IsMcpRunning)
        {
            StatusText = "请先连接 TIA Portal 项目后再搜索交叉引用。";
            return;
        }
        if (string.IsNullOrWhiteSpace(SearchSymbol))
        {
            StatusText = "请输入要搜索的符号。";
            return;
        }

        IsBusy = true;
        XrefResults.Clear();
        StatusText = "正在从当前项目导出块并搜索交叉引用: " + SearchSymbol;
        try
        {
            string? blocksDir = _lastBlocksDir;
            if (string.IsNullOrEmpty(blocksDir) || !Directory.Exists(blocksDir))
                blocksDir = await ExportBlocksToTempAsync();
            if (blocksDir == null)
            {
                StatusText = "块导出失败，无法搜索交叉引用。";
                return;
            }

            var results = AuditService.BuildCrossReference(blocksDir, SearchSymbol);
            foreach (var r in results) XrefResults.Add(r);
            StatusText = $"交叉引用「{SearchSymbol}」: 找到 {XrefResults.Count} 个块引用（基于当前项目）";
        }
        catch (Exception ex)
        {
            StatusText = "搜索失败: " + MainViewModel.FriendlyExceptionMessage(ex);
        }
        finally { IsBusy = false; }
    }

    // ── 筛选逻辑 ──

    private void SetFilter(object? param)
    {
        if (param is string s && !string.IsNullOrEmpty(s))
            Filter = s;
    }

    /// <summary>根据当前 Filter 重建三个过滤后的结果集合。</summary>
    private void RefreshFiltered()
    {
        _filteredUnused.Clear();
        _filteredAddr.Clear();
        _filteredDup.Clear();
        if (_unusedBlocks != null)
            foreach (var it in _unusedBlocks.Items)
                if (Filter == "All" || it.Severity.ToString() == Filter) _filteredUnused.Add(it);
        if (_addrConflicts != null)
            foreach (var it in _addrConflicts.Items)
                if (Filter == "All" || it.Severity.ToString() == Filter) _filteredAddr.Add(it);
        if (_dupNames != null)
            foreach (var it in _dupNames.Items)
                if (Filter == "All" || it.Severity.ToString() == Filter) _filteredDup.Add(it);
        OnPropertyChanged(nameof(ShowNoMatchUnused));
        OnPropertyChanged(nameof(ShowNoMatchAddr));
        OnPropertyChanged(nameof(ShowNoMatchDup));
    }
}
