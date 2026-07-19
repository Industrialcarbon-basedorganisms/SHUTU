using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using TiaOpennessWpf.Services;
using TiaOpennessWpf.Views;

namespace TiaOpennessWpf.ViewModels;

/// <summary>
/// 文档导出页视图模型：变量表 / 硬件清单 / 块清单 三类交付文档统一导出为 Excel 或 CSV。
/// 全部要求已连接 TIA Portal 项目（MCP），数据均从「当前活项目」实时拉取，
/// 以保证三张清单与项目版本一致（避免出现离线快照与在线硬件混用导致版本错位）。
/// 全部变量表、全部块均导出，且所有结果写入同一个「目标文件夹」。
/// </summary>
public sealed class DocExportViewModel : ViewModelBase, Prism.Regions.INavigationAware
{
    private string _statusText = "请先连接 TIA Portal 项目（右下角启动 MCP 并打开项目）。三类文档均从当前活项目实时导出，以保证交付文档与项目版本一致。";
    private bool _isBusy;
    private bool _isExcelSelected = true;
    private bool _isCsvSelected;
    private int _blockCount;
    private string _exportDir = "";
    private string _lastExportInfo = "";

    public DocExportViewModel() : this(App.MainVm) { }

    public DocExportViewModel(MainViewModel main)
    {
        _main = main;
        RefreshCmd = new RelayCommand(RefreshLiveAsync, () => !IsBusy && _main.IsMcpRunning);
        BrowseExportDirCmd = new RelayCommand(BrowseExportDir, () => !IsBusy);
        ExportTagTableCmd = new RelayCommand(ExportTagTablesAsync, () => !IsBusy && _main.IsMcpRunning);
        ExportHardwareCmd = new RelayCommand(ExportHardwareAsync, () => !IsBusy && _main.IsMcpRunning);
        ExportBlocksCmd = new RelayCommand(ExportBlocksAsync, () => !IsBusy && _main.IsMcpRunning);
        ExportAllCmd = new RelayCommand(ExportAllAsync, () => !IsBusy && _main.IsMcpRunning);

        // 跟随 MCP 状态变化刷新在线列表与命令可用性
        _main.PropertyChanged += OnMainPropertyChanged;

        // 若构造时已连接，立即拉取一次
        if (_main.IsMcpRunning) _ = RefreshLiveAsync();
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

    private readonly MainViewModel _main;

    // ── 属性 ──

    public string StatusText { get => _statusText; set => Set(ref _statusText, value); }

    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (Set(ref _isBusy, value))
            {
                RefreshCmd.RaiseCanExecuteChanged();
                BrowseExportDirCmd.RaiseCanExecuteChanged();
                ExportTagTableCmd.RaiseCanExecuteChanged();
                ExportHardwareCmd.RaiseCanExecuteChanged();
                ExportBlocksCmd.RaiseCanExecuteChanged();
                ExportAllCmd.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>导出格式：Excel（.xlsx）。与 CSV 互斥，顶部单选。</summary>
    public bool IsExcelSelected
    {
        get => _isExcelSelected;
        set
        {
            if (Set(ref _isExcelSelected, value) && value)
            {
                _isCsvSelected = false;
                OnPropertyChanged(nameof(IsCsvSelected));
                OnPropertyChanged(nameof(FormatHint));
            }
        }
    }

    /// <summary>导出格式：CSV（.csv）。与 Excel 互斥。</summary>
    public bool IsCsvSelected
    {
        get => _isCsvSelected;
        set
        {
            if (Set(ref _isCsvSelected, value) && value)
            {
                _isExcelSelected = false;
                OnPropertyChanged(nameof(IsExcelSelected));
                OnPropertyChanged(nameof(FormatHint));
            }
        }
    }

    /// <summary>当前格式说明（顶部提示）。</summary>
    public string FormatHint => IsCsvSelected
        ? "当前格式：CSV（纯文本，兼容性最好，无样式）"
        : "当前格式：Excel（带表头/冻结行/自动列宽，适合直接交付）";

    /// <summary>统一的目标文件夹：全部变量表 / 块清单 / 硬件清单 均写入此文件夹。</summary>
    public string ExportDir { get => _exportDir; set => Set(ref _exportDir, value); }

    /// <summary>当前已连接项目中的变量表名称列表（实时拉取）。</summary>
    public ObservableCollection<string> TagTableFiles { get; } = new();

    /// <summary>可导出的变量表数量（导出前规模预览，来自当前项目）。</summary>
    public int TagTableCount => TagTableFiles.Count;

    /// <summary>当前项目中的程序块数量（导出前规模预览，来自当前项目）。</summary>
    public int BlockFileCount { get => _blockCount; private set => Set(ref _blockCount, value); }

    /// <summary>MCP 是否已连接（所有导出的前提）。</summary>
    public bool IsMcpConnected => _main.IsMcpRunning;

    /// <summary>未连 MCP 时显示引导提示（要求先连接项目）。</summary>
    public bool ShowMcpHint => !_main.IsMcpRunning;

    /// <summary>最近一次成功导出信息（时间 + 内容）。</summary>
    public string LastExportInfo { get => _lastExportInfo; private set => Set(ref _lastExportInfo, value); }

    // ── 命令 ──

    public RelayCommand RefreshCmd { get; }
    public RelayCommand BrowseExportDirCmd { get; }
    public RelayCommand ExportTagTableCmd { get; }
    public RelayCommand ExportHardwareCmd { get; }
    public RelayCommand ExportBlocksCmd { get; }
    public RelayCommand ExportAllCmd { get; }

    // ── 状态联动 ──

    private void OnMainPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsMcpRunning))
        {
            OnPropertyChanged(nameof(IsMcpConnected));
            OnPropertyChanged(nameof(ShowMcpHint));
            RefreshCmd.RaiseCanExecuteChanged();
            ExportTagTableCmd.RaiseCanExecuteChanged();
            ExportHardwareCmd.RaiseCanExecuteChanged();
            ExportBlocksCmd.RaiseCanExecuteChanged();
            ExportAllCmd.RaiseCanExecuteChanged();

            // 连接成功后立即拉取在线列表，供预览与选择
            if (_main.IsMcpRunning) _ = RefreshLiveAsync();
            else
            {
                TagTableFiles.Clear();
                BlockFileCount = 0;
                StatusText = "连接已断开。请重新连接 TIA Portal 项目后再导出，以保证文档版本一致。";
            }
        }
    }

    // ── 实时拉取（在线列表 / 预览）──

    /// <summary>从当前已连接项目实时拉取变量表列表与块数量，用于导出前预览。</summary>
    private async Task RefreshLiveAsync()
    {
        if (!_main.IsMcpRunning) return;
        if (IsBusy) return; // 防止 IsMcpRunning 连续变化时并发进入，造成列表重复填充
        IsBusy = true;
        try
        {
            var (tText, tErr) = await _main.RunAsync("tia_list_tag_tables", new(), "读取变量表列表", showBusy: false);
            TagTableFiles.Clear();
            if (!tErr)
                foreach (var name in DocExportService.ParseTagTableNames(tText))
                    TagTableFiles.Add(name);

            var (bText, bErr) = await _main.RunAsync("tia_list_blocks", new(), "读取块列表", showBusy: false);
            BlockFileCount = !bErr ? DocExportService.ParseBlocksList(bText).Count : 0;

            StatusText = $"已连接项目：{TagTableFiles.Count} 张变量表、{BlockFileCount} 个程序块。" +
                         "变量表 / 硬件清单 / 块清单 均从当前项目实时导出，全部写入同一文件夹。";
        }
        catch (Exception ex)
        {
            StatusText = "刷新在线列表失败: " + MainViewModel.FriendlyExceptionMessage(ex);
        }
        finally { IsBusy = false; }
    }

    // ── 格式 / 文件夹辅助 ──

    /// <summary>当前选中格式的扩展名。</summary>
    private string Ext => IsCsvSelected ? ".csv" : ".xlsx";

    /// <summary>解析并校验目标文件夹：已设置且存在则直接使用，否则弹出文件夹选择对话框。</summary>
    private string? PickOutputFolder(string title)
    {
        var dir = _exportDir?.Trim() ?? "";
        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) return dir;
        var dlg = new OpenFolderDialog { Title = title };
        return dlg.ShowDialog() == true ? dlg.FolderName : null;
    }

    private void BrowseExportDir()
    {
        var dlg = new OpenFolderDialog
        {
            Title = "选择导出目标文件夹（全部文档将写入此文件夹）",
        };
        if (dlg.ShowDialog() == true) ExportDir = dlg.FolderName;
    }

    private static bool IsExcelPath(string path)
        => path.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase);

    private void ReportSuccess(string message)
    {
        StatusText = "✅ " + message;
        LastExportInfo = $"上次导出：{DateTime.Now:HH:mm:ss}  —  {message}";
        _main.Notify.Success(message, "导出成功");
    }

    private void ReportError(string message)
    {
        StatusText = "❌ " + message;
        _main.Notify.Error(message, "导出失败");
    }

    // ── 单项写入（供单项与一键导出复用）──

    /// <summary>写入全部变量表。Excel 模式：合并为「变量表.xlsx」的多个选项卡；CSV 模式：每张表一个文件。</summary>
    private void WriteTagTables(List<TagTableData> tables, string outDir)
    {
        if (tables.Count == 0) return;
        if (IsExcelSelected)
            DocExportService.ExportAllTagTablesToExcel(tables, Path.Combine(outDir, "变量表" + Ext));
        else
            foreach (var data in tables)
                DocExportService.ExportTagTableToCsv(data, Path.Combine(outDir, "变量表_" + SafeFileName(data.TableName) + Ext));
    }

    private void WriteBlocks(List<BlockSummary> blocks, string path)
    {
        if (IsExcelPath(path)) DocExportService.ExportBlocksToExcel(blocks, path);
        else DocExportService.ExportBlocksToCsv(blocks, path);
    }

    private void WriteHardware(List<HardwareEntry> entries, string path)
    {
        if (IsExcelPath(path)) DocExportService.ExportHardwareToExcel(entries, path);
        else DocExportService.ExportHardwareToCsv(entries, path);
    }

    // ── 变量表导出（全部，实时，写入目标文件夹）──

    private async Task ExportTagTablesAsync()
    {
        var outDir = PickOutputFolder("选择变量表导出文件夹（全部变量表将写入此文件夹）");
        if (outDir == null) return;
        Directory.CreateDirectory(outDir);

        IsBusy = true;
        var okTables = new List<TagTableData>();
        var fail = new List<string>();
        try
        {
            var (tText, tErr) = await _main.RunAsync("tia_list_tag_tables", new(), "读取变量表列表");
            if (tErr) { ReportError("读取变量表列表失败: " + tText); return; }

            var names = DocExportService.ParseTagTableNames(tText);
            if (names.Count == 0) { ReportError("当前项目没有变量表可导出"); return; }

            foreach (var name in names)
            {
                try
                {
                    var (tagsText, e2) = await _main.RunAsync("tia_list_tags",
                        new() { ["tableName"] = name }, "读取变量表 " + name);
                    if (e2) { fail.Add(name); continue; }
                    okTables.Add(DocExportService.ParseTagsList(tagsText, name));
                }
                catch { fail.Add(name); }
            }

            if (okTables.Count == 0)
            {
                ReportError("所有变量表读取失败（" + string.Join("、", fail) + "）");
                return;
            }

            WriteTagTables(okTables, outDir);
            var msg = IsExcelSelected
                ? $"已导出 {okTables.Count} 张变量表（同一 Excel 文件的不同选项卡）→ {Path.Combine(outDir, "变量表" + Ext)}"
                : $"已导出 {okTables.Count} 张变量表 → {outDir}";
            if (fail.Count > 0) msg += $"，失败 {fail.Count} 张（{string.Join("、", fail)}）";
            ReportSuccess(msg);
        }
        catch (Exception ex)
        {
            ReportError("导出变量表失败: " + MainViewModel.FriendlyExceptionMessage(ex));
        }
        finally { IsBusy = false; }
    }

    // ── 硬件清单导出（实时，需 MCP，写入目标文件夹）──

    private async Task ExportHardwareAsync()
    {
        var outDir = PickOutputFolder("选择硬件清单导出文件夹");
        if (outDir == null) return;
        Directory.CreateDirectory(outDir);

        IsBusy = true;
        StatusText = "正在从 TIA Portal 获取硬件配置…";
        try
        {
            var (text, err) = await _main.RunAsync("tia_list_hardware_config", new(), "获取硬件配置");
            if (err)
            {
                ReportError("获取硬件配置失败: " + text);
                return;
            }

            var entries = DocExportService.ParseHardwareConfig(text);
            WriteHardware(entries, Path.Combine(outDir, "硬件清单" + Ext));
            ReportSuccess($"已导出硬件清单 ({entries.Count} 个模块) → {Path.Combine(outDir, "硬件清单" + Ext)}");
        }
        catch (Exception ex)
        {
            ReportError("导出硬件清单失败: " + MainViewModel.FriendlyExceptionMessage(ex));
        }
        finally { IsBusy = false; }
    }

    // ── 块清单导出（全部，实时，写入目标文件夹）──

    private async Task ExportBlocksAsync()
    {
        var outDir = PickOutputFolder("选择块清单导出文件夹");
        if (outDir == null) return;
        Directory.CreateDirectory(outDir);

        IsBusy = true;
        try
        {
            var (text, err) = await _main.RunAsync("tia_list_blocks", new(), "读取块清单");
            if (err)
            {
                ReportError("读取块清单失败: " + text);
                return;
            }

            var blocks = DocExportService.ParseBlocksList(text);
            var path = Path.Combine(outDir, "块清单" + Ext);
            WriteBlocks(blocks, path);
            ReportSuccess($"已导出块清单 ({blocks.Count} 个块) → {path}");
        }
        catch (Exception ex)
        {
            ReportError("导出块清单失败: " + MainViewModel.FriendlyExceptionMessage(ex));
        }
        finally { IsBusy = false; }
    }

    // ── 一键导出全部（全部实时，需 MCP，写入同一文件夹）──

    /// <summary>
    /// 把当前连接项目中的三类文档（全部变量表 + 块清单 + 硬件清单）按统一格式导出到同一文件夹。
    /// 全部从活项目实时拉取，保证版本一致。
    /// </summary>
    private async Task ExportAllAsync()
    {
        var outDir = PickOutputFolder("选择导出目标文件夹（全部文档将写入此文件夹）");
        if (outDir == null) return;
        Directory.CreateDirectory(outDir);

        IsBusy = true;
        StatusText = "正在从当前项目批量导出…";
        var ok = new List<string>();
        var fail = new List<string>();
        try
        {
            // ① 变量表（全部，逐表拉取后合并）
            var tagTables = new List<TagTableData>();
            var (tText, tErr) = await _main.RunAsync("tia_list_tag_tables", new(), "读取变量表列表");
            if (!tErr)
            {
                foreach (var name in DocExportService.ParseTagTableNames(tText))
                {
                    try
                    {
                        var (tagsText, e2) = await _main.RunAsync("tia_list_tags",
                            new() { ["tableName"] = name }, "读取变量表 " + name);
                        if (e2) { fail.Add($"变量表「{name}」"); continue; }
                        tagTables.Add(DocExportService.ParseTagsList(tagsText, name));
                        ok.Add($"变量表「{name}」");
                    }
                    catch { fail.Add($"变量表「{name}」"); }
                }
                if (tagTables.Count > 0)
                {
                    WriteTagTables(tagTables, outDir);
                    if (IsExcelSelected) ok.Add("变量表(合并单文件)");
                }
            }
            else fail.Add("变量表列表");

            // ② 块清单
            try
            {
                var (bText, bErr) = await _main.RunAsync("tia_list_blocks", new(), "读取块清单");
                if (!bErr)
                {
                    var blocks = DocExportService.ParseBlocksList(bText);
                    WriteBlocks(blocks, Path.Combine(outDir, "块清单" + Ext));
                    ok.Add($"块清单({blocks.Count})");
                }
                else fail.Add("块清单");
            }
            catch { fail.Add("块清单"); }

            // ③ 硬件清单（实时）
            try
            {
                var (hText, hErr) = await _main.RunAsync("tia_list_hardware_config", new(), "获取硬件配置");
                if (!hErr)
                {
                    var entries = DocExportService.ParseHardwareConfig(hText);
                    WriteHardware(entries, Path.Combine(outDir, "硬件清单" + Ext));
                    ok.Add($"硬件清单({entries.Count})");
                }
                else fail.Add("硬件清单");
            }
            catch { fail.Add("硬件清单"); }

            if (ok.Count == 0 && fail.Count == 0)
            {
                ReportError("没有可导出的内容（项目为空）");
                return;
            }

            var msg = $"批量导出完成：成功 {ok.Count} 项 → {outDir}";
            if (fail.Count > 0) msg += $"，失败 {fail.Count} 项（{string.Join("、", fail)}）";
            ReportSuccess(msg);
        }
        catch (Exception ex)
        {
            ReportError("批量导出失败: " + MainViewModel.FriendlyExceptionMessage(ex));
        }
        finally { IsBusy = false; }
    }

    /// <summary>文件名安全化（去除路径非法字符）。</summary>
    private static string SafeFileName(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        return name;
    }
}
