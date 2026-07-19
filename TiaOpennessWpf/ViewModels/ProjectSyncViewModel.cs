using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using TiaOpennessWpf.Services;

namespace TiaOpennessWpf.ViewModels;

/// <summary>
/// 跨项目同步 页面视图模型。
/// 从源目录（快照或导出文件夹）批量迁移块/变量表/UDT 到当前 TIA 项目。
/// </summary>
public sealed class ProjectSyncViewModel : ViewModelBase
{
    private readonly MainViewModel _main;
    private readonly ProjectSnapshotService _snapSvc = new();

    private string _sourceDir = "";
    private string _statusText = "选择源目录后点「扫描」加载可迁移的文件，勾选后点「同步」批量导入。";
    private bool _isBusy;
    private bool _autoSnapshot = true;

    public ProjectSyncViewModel() : this(App.MainVm) { }

    public ProjectSyncViewModel(MainViewModel main)
    {
        _main = main;

        BrowseCmd = new RelayCommand(Browse);
        ScanCmd = new RelayCommand(Scan, () => !IsBusy && !string.IsNullOrWhiteSpace(SourceDir));
        SyncCmd = new RelayCommand(SyncAsync, () => !IsBusy && AnySelected());
        SelectAllCmd = new RelayCommand(SelectAll, () => Items.Count > 0);
        UnselectAllCmd = new RelayCommand(UnselectAll, () => Items.Count > 0);

        // 默认指向 test_exports，便于直接联调
        var testDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", "test_exports");
        if (Directory.Exists(testDir)) SourceDir = testDir;
    }

    // ── 属性 ──

    public string SourceDir { get => _sourceDir; set => Set(ref _sourceDir, value); }

    public string StatusText { get => _statusText; set => Set(ref _statusText, value); }

    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (Set(ref _isBusy, value))
            {
                ScanCmd?.RaiseCanExecuteChanged();
                SyncCmd?.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>同步成功后是否自动基于当前项目创建快照并纳入版本控制（默认开启）。</summary>
    public bool AutoSnapshot
    {
        get => _autoSnapshot;
        set => Set(ref _autoSnapshot, value);
    }

    /// <summary>源目录中可迁移的文件列表。</summary>
    public ObservableCollection<SyncItem> Items { get; } = new();

    // ── 命令 ──

    public RelayCommand BrowseCmd { get; }
    public RelayCommand ScanCmd { get; }
    public RelayCommand SyncCmd { get; }
    public RelayCommand SelectAllCmd { get; }
    public RelayCommand UnselectAllCmd { get; }

    // ── 命令实现 ──

    private void Browse()
    {
        var dlg = new OpenFolderDialog
        {
            Title = "选择快照目录或导出文件夹（需含 blocks/ tags/ types/ 子目录）",
        };
        if (dlg.ShowDialog() == true)
            SourceDir = dlg.FolderName;
    }

    /// <summary>扫描源目录的 blocks/ tags/ types/ 子目录，填充 Items。</summary>
    private void Scan()
    {
        Items.Clear();
        if (string.IsNullOrWhiteSpace(SourceDir) || !Directory.Exists(SourceDir))
        {
            StatusText = "源目录不存在或未选择";
            return;
        }

        try
        {
            AddFiles("块", "blocks");
            AddFiles("变量表", "tags");
            AddFiles("类型", "types");

            var total = Items.Count;
            StatusText = total == 0
                ? "未在源目录中找到 blocks/ tags/ types/ 子目录下的 XML 文件"
                : $"扫描完成：共 {total} 个文件（块 {CountCat("块")} / 变量表 {CountCat("变量表")} / 类型 {CountCat("类型")}）";
        }
        catch (Exception ex)
        {
            StatusText = "扫描失败: " + MainViewModel.FriendlyExceptionMessage(ex);
        }
        finally
        {
            SelectAllCmd?.RaiseCanExecuteChanged();
            UnselectAllCmd?.RaiseCanExecuteChanged();
            SyncCmd?.RaiseCanExecuteChanged();
        }
    }

    private void AddFiles(string category, string subDirName)
    {
        foreach (var dir in ResolveSubDirs(subDirName))
        {
            foreach (var f in Directory.GetFiles(dir, "*.xml"))
            {
                Items.Add(new SyncItem
                {
                    FileName = Path.GetFileName(f),
                    FilePath = f,
                    Category = category,
                });
            }
        }
    }

    /// <summary>解析子目录：直接 SourceDir/sub，或快照时间戳子目录下的 sub。</summary>
    private IEnumerable<string> ResolveSubDirs(string subName)
    {
        var direct = Path.Combine(SourceDir, subName);
        if (Directory.Exists(direct)) yield return direct;

        foreach (var sub in Directory.GetDirectories(SourceDir))
        {
            var nested = Path.Combine(sub, subName);
            if (Directory.Exists(nested)) yield return nested;
        }
    }

    private int CountCat(string cat) => Items.Count(i => i.Category == cat);

    private bool AnySelected() => Items.Any(i => i.IsSelected);

    private void SelectAll()
    {
        foreach (var it in Items) it.IsSelected = true;
        SyncCmd?.RaiseCanExecuteChanged();
    }

    private void UnselectAll()
    {
        foreach (var it in Items) it.IsSelected = false;
        SyncCmd?.RaiseCanExecuteChanged();
    }

    /// <summary>批量导入勾选项到当前项目。</summary>
    private async Task SyncAsync()
    {
        if (!_main.IsMcpRunning)
        {
            StatusText = "MCP 服务未启动 — 跨项目同步需要连接 TIA Portal。请先在右下角状态栏启动 MCP。";
            _main.Notify.Warning(
                "跨项目同步需要连接 TIA Portal。\n\n请先在右下角状态栏启动 MCP 服务。",
                "无法同步");
            return;
        }

        var selected = Items.Where(i => i.IsSelected).ToList();
        if (selected.Count == 0)
        {
            StatusText = "请先勾选要同步的文件";
            return;
        }

        IsBusy = true;
        var log = new System.Text.StringBuilder();
        log.AppendLine($"开始同步 {selected.Count} 个文件…");
        StatusText = log.ToString();

        int ok = 0, fail = 0;
        try
        {
            foreach (var item in selected)
            {
                string tool;
                string label;
                switch (item.Category)
                {
                    case "块":
                        tool = "tia_import_block_from_file";
                        label = "导入块 " + item.FileName;
                        break;
                    case "变量表":
                        tool = "tia_import_tag_table";
                        label = "导入变量表 " + item.FileName;
                        break;
                    case "类型":
                        tool = "tia_import_udt";
                        label = "导入类型 " + item.FileName;
                        break;
                    default:
                        log.AppendLine($"  ⏭ 跳过未知类别: {item.FileName}");
                        StatusText = log.ToString();
                        continue;
                }

                try
                {
                    var (text, isError) = await _main.RunAsync(tool, new() { ["filePath"] = item.FilePath }, label);
                    if (isError)
                    {
                        fail++;
                        log.AppendLine($"  ✗ {item.FileName}（{item.Category}）失败: {text}");
                    }
                    else
                    {
                        ok++;
                        log.AppendLine($"  ✓ {item.FileName}（{item.Category}）");
                    }
                }
                catch (Exception ex)
                {
                    fail++;
                    log.AppendLine($"  ✗ {item.FileName}（{item.Category}）异常: {MainViewModel.FriendlyExceptionMessage(ex)}");
                }

                StatusText = log.ToString();
            }

            log.AppendLine();
            log.AppendLine($"同步完成：成功 {ok}，失败 {fail}，共 {selected.Count}");
            StatusText = log.ToString();

            // 同步成功后，把导入结果纳入版本控制快照（默认开启）
            if (ok > 0 && _autoSnapshot)
            {
                try
                {
                    var root = ResolveSnapshotRoot();
                    log.AppendLine();
                    log.AppendLine("正在创建快照以纳入版本控制…");
                    StatusText = log.ToString();

                    var info = await _snapSvc.CreateSnapshotAsync(root,
                        (tool, args, label) => _main.RunAsync(tool, args, label));
                    log.AppendLine($"已创建快照: {info.Name}（块:{info.BlockCount} 变量表:{info.TagTableCount} 类型:{info.TypeCount}）");
                    StatusText = log.ToString();

                    var snapRoot = ProjectSnapshotService.GetSnapRoot(root);
                    if (GitService.IsGitAvailable() && GitService.IsRepository(snapRoot))
                    {
                        var committed = GitService.CommitSnapshot(snapRoot, $"跨项目同步：导入 {ok} 项");
                        log.AppendLine(committed
                            ? "已自动提交到 git 版本库。"
                            : "快照已保存，但 git 提交未成功（可到版本控制页手动提交）。");
                    }
                    else
                    {
                        log.AppendLine("快照已保存（未初始化 git，可到版本控制页初始化并提交）。");
                    }
                    StatusText = log.ToString();
                    _main.Notify.Success($"同步完成（{ok} 项），并已创建快照 {info.Name}");
                }
                catch (Exception ex)
                {
                    log.AppendLine("自动创建快照失败: " + MainViewModel.FriendlyExceptionMessage(ex));
                    StatusText = log.ToString();
                    _main.Notify.Warning("同步成功，但自动创建快照失败：" + MainViewModel.FriendlyExceptionMessage(ex));
                }
            }
            else if (ok > 0)
            {
                _main.Notify.Success($"同步完成：成功 {ok}，失败 {fail}");
            }
            else
            {
                _main.Notify.Warning($"同步完成，但全部失败：{fail} 项");
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>解析快照存储根目录：优先用版本控制页上次使用的项目目录，否则用当前工作目录。</summary>
    private static string ResolveSnapshotRoot()
    {
        var saved = SettingsViewModel.Current.LastProjectRoot;
        if (!string.IsNullOrWhiteSpace(saved) && Directory.Exists(saved)) return saved;
        return Directory.GetCurrentDirectory();
    }
}

/// <summary>
/// 跨项目同步中的可迁移文件条目。
/// </summary>
public sealed class SyncItem : ViewModelBase
{
    public string FileName { get; set; } = "";
    public string FilePath { get; set; } = "";
    public string Category { get; set; } = ""; // 块/变量表/类型

    private bool _isSelected;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }

    public string CategoryIcon => Category switch
    {
        "块" => "📦",
        "变量表" => "🏷",
        "类型" => "📐",
        _ => "📄",
    };
}
