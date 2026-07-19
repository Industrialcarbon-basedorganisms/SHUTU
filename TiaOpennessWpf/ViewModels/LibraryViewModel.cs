using System.Collections.ObjectModel;
using System.Windows;

namespace TiaOpennessWpf.ViewModels;

/// <summary>
/// 库 / 主副本 页面视图模型：打开/关闭全局库、列出主副本、从主副本创建块或类型。
/// 对应 MCP 工具 tia_open_library / tia_close_library / tia_list_master_copies / tia_create_from_master_copy。
/// </summary>
public sealed class LibraryViewModel : ViewModelBase
{
    private readonly MainViewModel _main;
    private string _libraryPath = string.Empty;
    private string _saveDir = string.Empty;
    private bool _readWrite;
    private string _masterCopyName = string.Empty;
    private string _kind = "block";
    private string _blockGroupName = string.Empty;
    private string _results = "点「列出主副本」查看当前已打开全局库里的标准化块/类型。";
    private readonly ObservableCollection<string> _masterCopies = new();
    private bool _isBusy;

    public LibraryViewModel() : this(App.MainVm) { }

    public LibraryViewModel(MainViewModel main)
    {
        _main = main;
        OpenCmd = new RelayCommand(() => OpenAsync(), () => !IsBusy);
        CloseCmd = new RelayCommand(() => CloseAsync(), () => !IsBusy);
        ListCmd = new RelayCommand(() => ListAsync(), () => !IsBusy);
        CreateCmd = new RelayCommand(() => CreateAsync(),
            () => !IsBusy && !string.IsNullOrWhiteSpace(MasterCopyName));
        SaveCmd = new RelayCommand(() => SaveAsync(false), () => !IsBusy);
        SaveAsCmd = new RelayCommand(() => SaveAsync(true), () => !IsBusy);
        ImportAllCmd = new RelayCommand(() => ImportAllAsync(), () => !IsBusy && _masterCopies.Count > 0);
    }

    public string LibraryPath { get => _libraryPath; set => Set(ref _libraryPath, value); }
    public string SaveDir { get => _saveDir; set => Set(ref _saveDir, value); }
    public bool ReadWrite { get => _readWrite; set => Set(ref _readWrite, value); }
    public string MasterCopyName
    {
        get => _masterCopyName;
        set { if (Set(ref _masterCopyName, value)) CreateCmd.RaiseCanExecuteChanged(); }
    }
    public string Kind { get => _kind; set => Set(ref _kind, value); }
    public string BlockGroupName { get => _blockGroupName; set => Set(ref _blockGroupName, value); }

    public ObservableCollection<string> MasterCopies => _masterCopies;

    public string Results
    {
        get => _results;
        set => Set(ref _results, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (!Set(ref _isBusy, value)) return;
            OpenCmd.RaiseCanExecuteChanged();
            CloseCmd.RaiseCanExecuteChanged();
            ListCmd.RaiseCanExecuteChanged();
            CreateCmd.RaiseCanExecuteChanged();
            SaveCmd.RaiseCanExecuteChanged();
            SaveAsCmd.RaiseCanExecuteChanged();
            ImportAllCmd.RaiseCanExecuteChanged();
        }
    }

    public RelayCommand OpenCmd { get; }
    public RelayCommand CloseCmd { get; }
    public RelayCommand ListCmd { get; }
    public RelayCommand CreateCmd { get; }
    public RelayCommand SaveCmd { get; }
    public RelayCommand SaveAsCmd { get; }
    /// <summary>一键导入当前库的全部主副本（块+类型）到当前 PLC。</summary>
    public RelayCommand ImportAllCmd { get; }

    private async Task OpenAsync()
    {
        if (string.IsNullOrWhiteSpace(LibraryPath))
        {
            _main.AppendLog("请填写全局库文件路径（.alxx）");
            return;
        }
        IsBusy = true;
        try
        {
            var (text, _) = await _main.RunAsync("tia_open_library",
                new() { ["libraryPath"] = LibraryPath, ["readWrite"] = ReadWrite },
                "打开全局库 " + LibraryPath);
            Results = text;
        }
        finally { IsBusy = false; }
    }

    private async Task CloseAsync()
    {
        IsBusy = true;
        try
        {
            var (text, _) = await _main.RunAsync("tia_close_library", new(), "关闭全局库");
            Results = text;
            _masterCopies.Clear();
        }
        finally { IsBusy = false; }
    }

    private async Task ListAsync()
    {
        IsBusy = true;
        try
        {
            var (text, _) = await _main.RunAsync("tia_list_master_copies", new(), "列出主副本");
            Results = text;
            _masterCopies.Clear();
            foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
            {
                var t = line.Trim();
                if (t.StartsWith("- "))
                    _masterCopies.Add(t.Substring(2));
            }
        }
        finally { IsBusy = false; }
    }

    private async Task CreateAsync()
    {
        if (string.IsNullOrWhiteSpace(MasterCopyName)) return;
        IsBusy = true;
        try
        {
            var args = new Dictionary<string, object?>
            {
                ["masterCopyName"] = MasterCopyName,
                ["kind"] = Kind
            };
            if (!string.IsNullOrWhiteSpace(BlockGroupName))
                args["blockGroupName"] = BlockGroupName;
            var (text, _) = await _main.RunAsync("tia_create_from_master_copy",
                args, "从主副本创建 " + MasterCopyName);
            Results = text;
        }
        finally { IsBusy = false; }
    }

    private async Task SaveAsync(bool asNew)
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            var args = new Dictionary<string, object?>();
            if (asNew && !string.IsNullOrWhiteSpace(SaveDir))
                args["targetDir"] = SaveDir.Trim();
            var (text, _) = await _main.RunAsync("tia_save_library", args,
                asNew && !string.IsNullOrWhiteSpace(SaveDir) ? "另存库 " + SaveDir.Trim() : "保存库");
            Results = text;
        }
        finally { IsBusy = false; }
    }

    /// <summary>一键导入当前库的全部主副本：先按 block 类型导入，再按 type 类型导入 UDT。</summary>
    private async Task ImportAllAsync()
    {
        if (_masterCopies.Count == 0) return;
        IsBusy = true;
        int ok = 0, fail = 0;
        Results = $"开始批量导入 {_masterCopies.Count} 个主副本…\n";
        try
        {
            // 先尝试 block 类型导入
            foreach (var name in _masterCopies.ToList())
            {
                var (text, err) = await _main.RunAsync("tia_create_from_master_copy",
                    new() { ["masterCopyName"] = name, ["kind"] = "block" },
                    "导入块 " + name);
                if (err)
                {
                    // block 失败可能是类型（UDT），尝试 type
                    var (text2, err2) = await _main.RunAsync("tia_create_from_master_copy",
                        new() { ["masterCopyName"] = name, ["kind"] = "type" },
                        "导入类型 " + name);
                    if (err2)
                    {
                        fail++;
                        Results += $"  ✗ {name}: {text2.Split('\n').FirstOrDefault()}\n";
                    }
                    else
                    {
                        ok++;
                        Results += $"  ✓ {name} (类型)\n";
                    }
                }
                else
                {
                    ok++;
                    Results += $"  ✓ {name} (块)\n";
                }
            }
            Results += $"\n导入完成: 成功 {ok} / 失败 {fail}";
        }
        finally { IsBusy = false; }
    }
}
