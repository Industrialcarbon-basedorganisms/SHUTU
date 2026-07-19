using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using Microsoft.Win32;
using TiaOpennessWpf.Services;
using TiaOpennessWpf.Views;

namespace TiaOpennessWpf.ViewModels;

/// <summary>
/// 版本控制页视图模型：项目快照创建、整包备份/恢复、快照历史、差异比较、Git 集成。
/// 整包备份通过 Openness 归档整个项目为 .zap1x（含硬件/HMI/库等全部内容），
/// 与 blocks/tags/types 的语义快照互补，使从 Git 下载后能够完整重建工程。
/// </summary>
public sealed class VersionControlViewModel : ViewModelBase, Prism.Regions.INavigationAware
{
    private readonly MainViewModel _main;
    private readonly ProjectSnapshotService _snapSvc = new();

    private string _projectRoot = "";
    private string _statusText = "请选择项目根目录";
    private bool _isBusy;
    private SnapshotInfo? _selectedSnapshot;
    private SnapshotInfo? _compareFrom;
    private SnapshotDiff? _diffResult;
    private FileChange? _selectedChange;
    private string _diffDetail = "";
    private bool _gitAvailable;
    private bool _isGitRepo;
    private string _commitMessage = "";
    private string _remoteUrl = "";
    private bool _hasRemote;
    private BackupInfo? _selectedBackup;

    public VersionControlViewModel() : this(App.MainVm) { }

    public VersionControlViewModel(MainViewModel main)
    {
        _main = main;
        BrowseCmd = new RelayCommand(Browse);
        CreateSnapshotCmd = new RelayCommand(CreateSnapshotAsync, () => !IsBusy && !string.IsNullOrEmpty(ProjectRoot));
        CompareCmd = new RelayCommand(Compare, () => !IsBusy && CompareFrom != null && SelectedSnapshot != null);
        InitGitCmd = new RelayCommand(InitGit, () => GitAvailable && !IsGitRepo);
        CommitCmd = new RelayCommand(CommitAsync, () => GitAvailable && IsGitRepo && !IsBusy);
        PushCmd = new RelayCommand(PushAsync, () => GitAvailable && IsGitRepo && HasRemote && !IsBusy);
        PullCmd = new RelayCommand(PullAsync, () => GitAvailable && IsGitRepo && HasRemote && !IsBusy);
        SetRemoteCmd = new RelayCommand(SetRemote, () => GitAvailable && !IsBusy);
        RefreshCmd = new RelayCommand(Refresh, () => !IsBusy);
        SetCompareFromCmd = new RelayCommand<SnapshotInfo>(SetCompareFrom, s => s != null);
        BackupCmd = new RelayCommand(BackupAsync, () => !IsBusy && _main.IsMcpRunning);
        RestoreCmd = new RelayCommand(RestoreAsync, () => !IsBusy && SelectedBackup != null && _main.IsMcpRunning);
        DeleteSnapshotCmd = new RelayCommand(DeleteSnapshot, () => !IsBusy && SelectedSnapshot != null);
        OpenSnapshotFolderCmd = new RelayCommand(OpenSnapshotFolder, () => SelectedSnapshot != null);
        DeleteBackupCmd = new RelayCommand(DeleteBackup, () => !IsBusy && SelectedBackup != null);
        OpenBackupFolderCmd = new RelayCommand(OpenBackupFolder, () => SelectedBackup != null);
        QuickCompareCmd = new RelayCommand(QuickCompare, () => !IsBusy && SelectedSnapshot != null);
        ViewCommitDetailCmd = new RelayCommand<GitCommitInfo>(ViewCommitDetail, c => c != null);

        // MCP 启动/停止会改变 Backup/Restore 的可执行性，订阅以刷新命令状态。
        // 否则即使连上 MCP，整包备份按钮也不会变亮（仅当 IsBusy 变化时才间接刷新）。
        // 命名方法以便 Dispose 时退订。
        _main.PropertyChanged += OnMainPropertyChanged;

        // 自动检测 git 可用性
        GitAvailable = GitService.IsGitAvailable();

        // 恢复上次使用的项目目录（优先于 exe 目录）
        var savedRoot = SettingsViewModel.Current.LastProjectRoot;
        ProjectRoot = !string.IsNullOrWhiteSpace(savedRoot) && Directory.Exists(savedRoot)
            ? savedRoot
            : Directory.GetCurrentDirectory();

        // 恢复已保存的远程仓库地址
        RemoteUrl = SettingsViewModel.Current.GitRemoteUrl ?? "";
    }

    private void OnMainPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsMcpRunning))
        {
            BackupCmd.RaiseCanExecuteChanged();
            RestoreCmd.RaiseCanExecuteChanged();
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

    public string ProjectRoot
    {
        get => _projectRoot;
        set
        {
            if (Set(ref _projectRoot, value))
            {
                // 持久化项目目录选择
                SettingsViewModel.Current.LastProjectRoot = value;
                StatusText = "项目目录: " + value;
                Refresh();
            }
        }
    }

    public string StatusText { get => _statusText; set => Set(ref _statusText, value); }
    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (Set(ref _isBusy, value))
            {
                CreateSnapshotCmd.RaiseCanExecuteChanged();
                CommitCmd.RaiseCanExecuteChanged();
                PushCmd.RaiseCanExecuteChanged();
                PullCmd.RaiseCanExecuteChanged();
                SetRemoteCmd.RaiseCanExecuteChanged();
                RefreshCmd.RaiseCanExecuteChanged();
                BackupCmd.RaiseCanExecuteChanged();
                RestoreCmd.RaiseCanExecuteChanged();
                DeleteSnapshotCmd.RaiseCanExecuteChanged();
                DeleteBackupCmd.RaiseCanExecuteChanged();
                QuickCompareCmd.RaiseCanExecuteChanged();
            }
        }
    }

    public bool GitAvailable
    {
        get => _gitAvailable;
        set
        {
            if (Set(ref _gitAvailable, value))
            {
                OnPropertyChanged(nameof(GitAvailableText));
                InitGitCmd.RaiseCanExecuteChanged();
                CommitCmd.RaiseCanExecuteChanged();
                PushCmd.RaiseCanExecuteChanged();
                PullCmd.RaiseCanExecuteChanged();
                BackupCmd.RaiseCanExecuteChanged();
            }
        }
    }
    /// <summary>底部状态栏显示：Git 是否可用（中文）。</summary>
    public string GitAvailableText => GitAvailable ? "可用" : "未安装";

    public bool IsGitRepo
    {
        get => _isGitRepo;
        set
        {
            if (Set(ref _isGitRepo, value))
            {
                OnPropertyChanged(nameof(GitRepoStatus));
                InitGitCmd.RaiseCanExecuteChanged();
                CommitCmd.RaiseCanExecuteChanged();
                BackupCmd.RaiseCanExecuteChanged();
            }
        }
    }
    /// <summary>底部状态栏显示：仓库初始化状态（中文）。</summary>
    public string GitRepoStatus => IsGitRepo ? "已初始化" : "未初始化";

    public string CommitMessage { get => _commitMessage; set => Set(ref _commitMessage, value); }
    public string RemoteUrl { get => _remoteUrl; set => Set(ref _remoteUrl, value); }
    public bool HasRemote
    {
        get => _hasRemote;
        set
        {
            if (Set(ref _hasRemote, value))
            {
                OnPropertyChanged(nameof(RemoteStatus));
                PushCmd.RaiseCanExecuteChanged();
                PullCmd.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>
    /// 远程仓库状态：简化显示（已绑定/未绑定），完整地址靠 UI Tooltip 呈现。
    /// </summary>
    public string RemoteStatus => HasRemote ? "已绑定" : "未绑定";

    public ObservableCollection<SnapshotInfo> Snapshots { get; } = new();
    public ObservableCollection<GitCommitInfo> GitHistory { get; } = new();
    public ObservableCollection<BackupInfo> Backups { get; } = new();

    public SnapshotInfo? SelectedSnapshot
    {
        get => _selectedSnapshot;
        set
        {
            if (Set(ref _selectedSnapshot, value))
            {
                UpdateDiffDetail();
                CompareCmd.RaiseCanExecuteChanged();
                DeleteSnapshotCmd.RaiseCanExecuteChanged();
                OpenSnapshotFolderCmd.RaiseCanExecuteChanged();
                QuickCompareCmd.RaiseCanExecuteChanged();
            }
        }
    }

    public SnapshotInfo? CompareFrom
    {
        get => _compareFrom;
        set
        {
            if (Set(ref _compareFrom, value))
            {
                StatusText = $"基准: {value?.Name ?? "(无)"}  →  请选中目标快照后点「比较选中快照」";
                CompareCmd.RaiseCanExecuteChanged();
            }
        }
    }

    public SnapshotDiff? DiffResult { get => _diffResult; set => Set(ref _diffResult, value); }

    public FileChange? SelectedChange
    {
        get => _selectedChange;
        set
        {
            if (Set(ref _selectedChange, value))
            {
                UpdateDiffDetail();
            }
        }
    }

    public string DiffDetail { get => _diffDetail; set => Set(ref _diffDetail, value); }

    public BackupInfo? SelectedBackup
    {
        get => _selectedBackup;
        set
        {
            if (Set(ref _selectedBackup, value))
            {
                RestoreCmd.RaiseCanExecuteChanged();
                DeleteBackupCmd.RaiseCanExecuteChanged();
                OpenBackupFolderCmd.RaiseCanExecuteChanged();
            }
        }
    }

    // ── 命令 ──

    public RelayCommand BrowseCmd { get; }
    public RelayCommand CreateSnapshotCmd { get; }
    public RelayCommand CompareCmd { get; }
    public RelayCommand InitGitCmd { get; }
    public RelayCommand CommitCmd { get; }
    public RelayCommand PushCmd { get; }
    public RelayCommand PullCmd { get; }
    public RelayCommand SetRemoteCmd { get; }
    public RelayCommand RefreshCmd { get; }
    public RelayCommand BackupCmd { get; }
    public RelayCommand RestoreCmd { get; }
    /// <summary>将选中的快照设为比较基准（参数为 SnapshotInfo）。</summary>
    public RelayCommand<SnapshotInfo> SetCompareFromCmd { get; }
    /// <summary>删除选中的快照（带二次确认）。</summary>
    public RelayCommand DeleteSnapshotCmd { get; }
    /// <summary>在资源管理器中打开选中快照目录。</summary>
    public RelayCommand OpenSnapshotFolderCmd { get; }
    /// <summary>删除选中的整包备份（带二次确认）。</summary>
    public RelayCommand DeleteBackupCmd { get; }
    /// <summary>在资源管理器中打开备份目录。</summary>
    public RelayCommand OpenBackupFolderCmd { get; }
    /// <summary>与紧邻的上一个快照对比差异（一键）。</summary>
    public RelayCommand QuickCompareCmd { get; }
    /// <summary>查看某次提交的完整详情（变更文件 + 完整提交信息）。</summary>
    public RelayCommand<GitCommitInfo> ViewCommitDetailCmd { get; }

    // ── 命令实现 ──

    private void Browse()
    {
        var dlg = new OpenFolderDialog
        {
            Title = "选择 TIA 项目根目录",
        };
        if (dlg.ShowDialog() == true)
        {
            ProjectRoot = dlg.FolderName;
        }
    }

    private async Task CreateSnapshotAsync()
    {
        if (string.IsNullOrEmpty(ProjectRoot)) return;

        if (!_main.IsMcpRunning)
        {
            StatusText = "MCP 服务未启动 — 创建快照需要连接 TIA Portal。请先在右下角状态栏启动 MCP。";
            _main.Notify.Warning(
                "创建快照需要连接 TIA Portal。\n\n请先在右下角状态栏启动 MCP 服务。",
                "无法创建快照");
            return;
        }

        IsBusy = true;
        StatusText = "正在创建快照…";
        try
        {
            var info = await _snapSvc.CreateSnapshotAsync(ProjectRoot,
                (tool, args, label) => _main.RunAsync(tool, args, label));
            StatusText = $"快照创建完成: {info.Name}  (块:{info.BlockCount}  变量表:{info.TagTableCount}  类型:{info.TypeCount})"
                + (info.Errors.Count > 0 ? $"  警告:{info.Errors.Count}条" : "");

            // 自动 git 提交
            if (GitAvailable && IsGitRepo)
            {
                var msg = string.IsNullOrWhiteSpace(CommitMessage)
                    ? $"快照 {info.Name}"
                    : CommitMessage;
                GitService.CommitSnapshot(ProjectSnapshotService.GetSnapRoot(ProjectRoot), msg);
                CommitMessage = "";
                LoadGitHistory();
            }

            Refresh();
        }
        catch (Exception ex)
        {
            StatusText = "快照创建失败: " + MainViewModel.FriendlyExceptionMessage(ex);
        }
        finally { IsBusy = false; }
    }

    private void SetCompareFrom(SnapshotInfo? snap)
    {
        if (snap == null) return;
        CompareFrom = snap;
    }

    private void DeleteSnapshot()
    {
        if (SelectedSnapshot == null) return;
        var confirm = FluentMessageBox.Show(
            $"确定删除快照「{SelectedSnapshot.Name}」吗？\n\n该操作会永久删除此快照目录（含其下所有导出文件，不可恢复）。",
            "删除快照", NotifySeverity.Warning, FluentMessageBox.Buttons.YesNo);
        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            ProjectSnapshotService.DeleteSnapshot(SelectedSnapshot.Path);
            StatusText = "快照已删除: " + SelectedSnapshot.Name;
            SelectedSnapshot = null;
            Refresh();
        }
        catch (Exception ex)
        {
            StatusText = "删除快照失败: " + MainViewModel.FriendlyExceptionMessage(ex);
        }
    }

    private void OpenSnapshotFolder()
    {
        if (SelectedSnapshot != null)
            OpenFolder(SelectedSnapshot.Path);
    }

    private void DeleteBackup()
    {
        if (SelectedBackup == null) return;
        var confirm = FluentMessageBox.Show(
            $"确定删除整包备份「{SelectedBackup.Name}」吗？\n\n该操作会永久删除此 .zap1x 备份文件（不可恢复）。",
            "删除整包备份", NotifySeverity.Warning, FluentMessageBox.Buttons.YesNo);
        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            ProjectSnapshotService.DeleteBackup(SelectedBackup.FilePath);
            StatusText = "整包备份已删除: " + SelectedBackup.Name;
            SelectedBackup = null;
            RefreshBackups();
        }
        catch (Exception ex)
        {
            StatusText = "删除备份失败: " + MainViewModel.FriendlyExceptionMessage(ex);
        }
    }

    private void OpenBackupFolder()
    {
        if (SelectedBackup != null)
            OpenFolder(SelectedBackup.Dir);
    }

    /// <summary>打开资源管理器定位到指定路径（文件或目录）。</summary>
    private static void OpenFolder(string path)
    {
        try
        {
            if (Directory.Exists(path) || File.Exists(path))
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch { /* 打开失败不阻断主流程 */ }
    }

    private void QuickCompare()
    {
        if (SelectedSnapshot == null) return;
        // 取时间上紧邻的上一个快照作为基准
        var prev = Snapshots
            .Where(s => s.Path != SelectedSnapshot!.Path && s.Timestamp < SelectedSnapshot.Timestamp)
            .OrderByDescending(s => s.Timestamp)
            .FirstOrDefault();
        if (prev == null)
        {
            StatusText = "没有可对比的上一版快照（至少需要两个快照）";
            _main.Notify.Info("需要至少两个快照才能「对比上一版」。\n请先创建更多快照。", "提示");
            return;
        }
        CompareFrom = prev;
        Compare();
    }

    /// <summary>打开「提交详情」弹窗，展示该次提交的完整信息与变更文件清单。</summary>
    private void ViewCommitDetail(GitCommitInfo? commit)
    {
        if (commit == null) return;
        var snapRoot = ProjectSnapshotService.GetSnapRoot(ProjectRoot);
        var detail = GitService.GetCommitDetail(snapRoot, commit.Sha);
        var view = new CommitDetailView { DataContext = detail };
        var dlg = new BaseDialog("提交详情", view, 620, 500);
        view.CloseAction = dlg.Close;
        _main.ShowDialogWithMask(dlg);
    }

    private void Compare()
    {
        if (CompareFrom == null)
        {
            StatusText = "请先在快照列表中点击「设为基准」选择一个基准快照";
            _main.Notify.Info("请先在快照列表中点击「设为基准」选择一个基准快照，\n然后再选中另一个快照并点「比较选中快照」。",
                "操作提示");
            return;
        }
        if (SelectedSnapshot == null)
        {
            StatusText = "请选中目标快照（要对比的那个）";
            return;
        }
        if (CompareFrom.Path == SelectedSnapshot.Path)
        {
            StatusText = "基准快照和目标快照不能是同一个";
            return;
        }
        IsBusy = true;
        try
        {
            DiffResult = ProjectSnapshotService.CompareSnapshots(CompareFrom.Path, SelectedSnapshot.Path);
            StatusText = $"比较结果: {DiffResult.TotalChanges} 处变更"
                + $" (+{DiffResult.Added.Count} 新增 / -{DiffResult.Removed.Count} 删除 / *{DiffResult.Modified.Count} 修改)";
        }
        catch (Exception ex)
        {
            StatusText = "比较失败: " + MainViewModel.FriendlyExceptionMessage(ex);
        }
        finally { IsBusy = false; }
    }

    private void InitGit()
    {
        var snapRoot = ProjectSnapshotService.GetSnapRoot(ProjectRoot);
        if (GitService.InitRepository(snapRoot))
        {
            IsGitRepo = true;
            StatusText = "Git 仓库已初始化: " + snapRoot;
            LoadGitHistory();
        }
        else
        {
            StatusText = "Git 初始化失败";
        }
    }

    private async Task CommitAsync()
    {
        if (string.IsNullOrWhiteSpace(CommitMessage))
        {
            StatusText = "请输入提交信息";
            _main.Notify.Info("请输入提交信息后再点提交。", "提示");
            return;
        }
        var snapRoot = ProjectSnapshotService.GetSnapRoot(ProjectRoot);
        if (!IsGitRepo)
        {
            StatusText = "Git 仓库未初始化，请先点击「初始化 Git」";
            _main.Notify.Warning("请先点击「初始化 Git」创建本地仓库。", "无法提交");
            return;
        }
        // git add/commit 涉及磁盘扫描与对象写入，移到后台线程避免 UI 卡顿。
        var commitMsg = CommitMessage;
        var ok = await Task.Run(() => GitService.CommitSnapshot(snapRoot, commitMsg));
        if (ok)
        {
            StatusText = "提交成功: " + commitMsg;
            CommitMessage = "";
            LoadGitHistory();
            _main.Notify.Success($"提交成功！\n\n提交信息: {commitMsg}\n\n现在可以点击「推送」上传到远程仓库。",
                "提交成功");
        }
        else
        {
            StatusText = "提交失败 — 可能没有文件变更（快照内容与上次相同）";
            _main.Notify.Warning("提交失败。\n\n常见原因：\n• 没有创建新快照（内容没变化，git 跳过了空提交）\n• git 用户信息未配置\n\n请先点「创建快照」生成新内容后再提交。",
                "提交失败");
        }
    }

    private void SetRemote()
    {
        var view = new GitSettingsView();
        var vm = new GitSettingsViewModel();
        vm.IsRepoInitialized = IsGitRepo;
        // 把「初始化 Git 仓库」的低频操作下沉到设置弹窗（仅未初始化时可见）
        vm.InitRepoAction = () =>
        {
            var snapRoot = ProjectSnapshotService.GetSnapRoot(ProjectRoot);
            if (GitService.InitRepository(snapRoot))
            {
                IsGitRepo = true;
                vm.IsRepoInitialized = true;
                vm.HintText = "Git 仓库已初始化: " + snapRoot;
                // 初始化后若已有保存的远程地址，自动绑定
                var savedUrl = SettingsViewModel.Current.GitRemoteUrl;
                if (!string.IsNullOrWhiteSpace(savedUrl))
                {
                    GitService.AddRemote(snapRoot, savedUrl);
                    HasRemote = true;
                    RemoteUrl = savedUrl;
                }
            }
            else
            {
                vm.HintText = "Git 初始化失败";
            }
        };
        view.DataContext = vm;

        var dlg = new BaseDialog("Git 设置", view, 560, 420);
        vm.CloseAction = () => dlg.Close();
        vm.SavedAction = (url) =>
        {
            // 持久化已由 GitSettingsViewModel 完成，这里同步到 git 仓库
            RemoteUrl = url;
            if (GitAvailable && IsGitRepo)
            {
                var snapRoot = ProjectSnapshotService.GetSnapRoot(ProjectRoot);
                if (GitService.AddRemote(snapRoot, url))
                {
                    HasRemote = true;
                    StatusText = "远程仓库已绑定: " + url;
                }
            }
            else
            {
                StatusText = "远程地址已保存，将在 Git 仓库初始化后自动绑定";
            }
        };

        _main.ShowDialogWithMask(dlg);
    }

    private async Task PushAsync()
    {
        IsBusy = true;
        StatusText = "正在推送到远程仓库…（首次推送可能需要输入 Gitee/GitHub 账号密码）";
        try
        {
            var snapRoot = ProjectSnapshotService.GetSnapRoot(ProjectRoot);
            // 把同步的 git 网络操作（push 涉及远程交互，可能耗时数十秒）移到 ThreadPool，
            // 避免阻塞 UI 线程导致整个窗口冻结。
            var (success, output) = await Task.Run(() => GitService.Push(snapRoot));
            if (success)
            {
                StatusText = "推送成功 — 已上传到远程仓库";
                _main.Notify.Success(
                    $"推送成功！\n\n所有提交已上传到远程仓库。\n\n{output}",
                    "推送成功");
            }
            else
            {
                StatusText = "推送失败:\n" + output;
                _main.Notify.Warning(
                    $"推送失败。\n\n{output}\n\n常见原因：\n• 远程仓库地址错误\n• 账号密码未输入或错误\n• 网络问题",
                    "推送失败");
            }
        }
        catch (Exception ex)
        {
            StatusText = "推送异常: " + MainViewModel.FriendlyExceptionMessage(ex);
            FluentMessageBox.Show("推送异常: " + MainViewModel.FriendlyExceptionMessage(ex), severity: NotifySeverity.Error);
        }
        finally { IsBusy = false; }
    }

    private async Task PullAsync()
    {
        IsBusy = true;
        StatusText = "正在从远程仓库拉取…";
        try
        {
            var snapRoot = ProjectSnapshotService.GetSnapRoot(ProjectRoot);
            var (success, output) = await Task.Run(() => GitService.Pull(snapRoot));
            StatusText = success ? "拉取成功:\n" + output : "拉取失败:\n" + output;
            Refresh();
        }
        catch (Exception ex)
        {
            StatusText = "拉取异常: " + MainViewModel.FriendlyExceptionMessage(ex);
        }
        finally { IsBusy = false; }
    }

    private void Refresh()
    {
        if (string.IsNullOrEmpty(ProjectRoot)) return;
        IsBusy = true;
        try
        {
            // 刷新快照列表
            Snapshots.Clear();
            foreach (var s in ProjectSnapshotService.ListSnapshots(ProjectRoot))
                Snapshots.Add(s);

            // 刷新 git 状态
            var snapRoot = ProjectSnapshotService.GetSnapRoot(ProjectRoot);
            IsGitRepo = GitService.IsRepository(snapRoot);
            LoadGitHistory();

            // 刷新整包备份列表
            RefreshBackups();

            // 刷新远程仓库状态
            if (IsGitRepo)
            {
                HasRemote = GitService.HasRemote(snapRoot);
                if (HasRemote)
                {
                    RemoteUrl = GitService.GetRemoteUrl(snapRoot);
                }
                else
                {
                    // 如果全局设置中保存了远程地址，自动绑定到 git 仓库
                    var savedUrl = SettingsViewModel.Current.GitRemoteUrl;
                    if (!string.IsNullOrWhiteSpace(savedUrl))
                    {
                        GitService.AddRemote(snapRoot, savedUrl);
                        HasRemote = true;
                        RemoteUrl = savedUrl;
                    }
                    else
                    {
                        RemoteUrl = "";
                    }
                }
            }
            else
            {
                // 即使还没初始化 git，也加载已保存的远程地址（供状态栏 Tooltip 预览）
                RemoteUrl = SettingsViewModel.Current.GitRemoteUrl ?? "";
                HasRemote = false;
            }

            if (Snapshots.Count == 0)
                StatusText = "项目目录: " + ProjectRoot + "\n暂无快照。点击「创建快照」开始（需要 MCP 连接）。";
            else
                StatusText = $"已加载 {Snapshots.Count} 个快照";
        }
        catch (Exception ex)
        {
            StatusText = "刷新失败: " + MainViewModel.FriendlyExceptionMessage(ex);
        }
        finally { IsBusy = false; }
    }

    private void RefreshBackups()
    {
        Backups.Clear();
        foreach (var b in ProjectSnapshotService.ListBackups(ProjectRoot))
            Backups.Add(b);
    }

    private async Task BackupAsync()
    {
        if (!_main.IsMcpRunning)
        {
            StatusText = "MCP 服务未启动 — 整包备份需要连接 TIA Portal。请先启动 MCP。";
            _main.Notify.Warning(
                "整包备份需要连接 TIA Portal。\n\n请先在右下角状态栏启动 MCP 服务。",
                "无法备份");
            return;
        }

        IsBusy = true;
        StatusText = "正在归档整个项目（整包备份）…";
        try
        {
            var info = await _snapSvc.CreateFullBackupAsync(ProjectRoot,
                (tool, args, label) => _main.RunAsync(tool, args, label));
            if (info.IsError)
            {
                StatusText = "整包备份失败: " + info.Message;
                _main.Notify.Warning("整包备份失败:\n" + info.Message, "备份失败");
                return;
            }

            StatusText = "整包备份完成: " + info.Name;
            if (GitAvailable && IsGitRepo)
            {
                var msg = string.IsNullOrWhiteSpace(CommitMessage)
                    ? $"整包备份 {info.Name}"
                    : CommitMessage + " | 整包备份 " + info.Name;
                GitService.CommitSnapshot(ProjectSnapshotService.GetSnapRoot(ProjectRoot), msg);
                CommitMessage = "";
                LoadGitHistory();
                StatusText += " — 已提交到 Git 版本库。";
            }
            else if (GitAvailable && !IsGitRepo)
            {
                StatusText += "（Git 仓库未初始化，备份文件已生成，可在「设置」中初始化后提交）";
            }

            RefreshBackups();
            _main.Notify.Success(
                $"整包备份完成：{info.Name}\n\n该备份包含整个项目（硬件/HMI/库等全部内容），已纳入版本控制。",
                "备份成功");
        }
        catch (Exception ex)
        {
            StatusText = "整包备份异常: " + MainViewModel.FriendlyExceptionMessage(ex);
            _main.Notify.Warning("整包备份异常: " + MainViewModel.FriendlyExceptionMessage(ex), "备份异常");
        }
        finally { IsBusy = false; }
    }

    private async Task RestoreAsync()
    {
        if (SelectedBackup == null) return;
        var confirm = FluentMessageBox.Show(
            $"确定要恢复整包备份「{SelectedBackup.Name}」吗？\n\n这将关闭当前打开的项目并打开该备份。建议先保存当前工作。",
            "恢复整包备份", NotifySeverity.Warning, FluentMessageBox.Buttons.YesNo);
        if (confirm != MessageBoxResult.Yes) return;

        IsBusy = true;
        StatusText = "正在恢复整包备份: " + SelectedBackup.Name + "…";
        try
        {
            var args = new Dictionary<string, object?> { ["archivedFile"] = SelectedBackup.FilePath };
            var (text, isError) = await _main.RunAsync("tia_retrieve_project", args, "恢复整包备份 " + SelectedBackup.Name);
            if (isError)
            {
                StatusText = "恢复失败: " + text;
                _main.Notify.Warning("恢复失败:\n" + text, "恢复失败");
            }
            else
            {
                StatusText = "恢复完成: " + text + "（请在 TIA 中确认项目已切换）";
                _main.Notify.Success(
                    "整包备份已恢复。\n\n当前项目已被备份版本替换，建议刷新各页面。",
                    "恢复成功");
            }
        }
        catch (Exception ex)
        {
            StatusText = "恢复异常: " + MainViewModel.FriendlyExceptionMessage(ex);
        }
        finally { IsBusy = false; }
    }

    private void LoadGitHistory()
    {
        GitHistory.Clear();
        if (!IsGitRepo) return;
        var snapRoot = ProjectSnapshotService.GetSnapRoot(ProjectRoot);
        foreach (var c in GitService.GetHistory(snapRoot))
            GitHistory.Add(c);
    }

    private void UpdateDiffDetail()
    {
        if (SelectedChange == null || CompareFrom == null || SelectedSnapshot == null)
        {
            DiffDetail = "";
            return;
        }

        var textA = ProjectSnapshotService.ReadFileFromSnapshot(CompareFrom.Path, SelectedChange.RelativePath) ?? "(文件不存在)";
        var textB = ProjectSnapshotService.ReadFileFromSnapshot(SelectedSnapshot.Path, SelectedChange.RelativePath) ?? "(文件不存在)";

        // 简单逐行对比
        var linesA = textA.Split('\n');
        var linesB = textB.Split('\n');
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"=== {SelectedChange.DisplayName} ({SelectedChange.TypeLabel}) ===");
        sb.AppendLine($"--- {CompareFrom.Name}");
        sb.AppendLine($"+++ {SelectedSnapshot.Name}");
        sb.AppendLine();

        var maxLines = Math.Max(linesA.Length, linesB.Length);
        for (int i = 0; i < maxLines; i++)
        {
            var lineA = i < linesA.Length ? linesA[i].TrimEnd() : "";
            var lineB = i < linesB.Length ? linesB[i].TrimEnd() : "";
            if (lineA == lineB)
            {
                sb.AppendLine($"  {lineA}");
            }
            else
            {
                if (!string.IsNullOrEmpty(lineA)) sb.AppendLine($"- {lineA}");
                if (!string.IsNullOrEmpty(lineB)) sb.AppendLine($"+ {lineB}");
            }
        }
        DiffDetail = sb.ToString();
    }
}
