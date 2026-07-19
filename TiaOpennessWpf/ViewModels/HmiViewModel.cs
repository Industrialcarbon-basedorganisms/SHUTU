using System.Collections.ObjectModel;
using System.Windows;
using TiaOpennessWpf.Views;

namespace TiaOpennessWpf.ViewModels;

/// <summary>
/// HMI 画面（WinCC）页面视图模型：列出 HMI 设备画面（盘点），
/// 以及批量管理 WinCC 变量（列出/创建/删除），并支持从 PLC 变量批量导入为 HMI 外部变量。
/// 整包项目备份已纳入版本控制（见版本控制页），本页不再承担画面导出职责，
/// 仅作为 TIA 内的 HMI 编辑/盘点工具。
/// </summary>
public sealed class HmiViewModel : ViewModelBase
{
    private readonly MainViewModel _main;
    private string _deviceName = string.Empty;
    private string _hmiTableName = "Tag_table_1";
    private string _newHmiTagName = string.Empty;
    private string _newHmiTagDataType = string.Empty;
    private string _newHmiTagComment = string.Empty;
    private readonly ObservableCollection<string> _hmiTagTables = new();
    private string? _selectedHmiTagTable;
    private readonly ObservableCollection<string> _hmiTagList = new();
    private string? _selectedHmiTag;
    private string _results = "点「列出画面」查看 HMI 设备中的所有画面；点「列出变量」查看 WinCC 变量，可批量建/删；或从 PLC 变量一键导入。";
    private bool _isBusy;
    private readonly ObservableCollection<string> _screens = new();
    private string? _selectedScreen;

    // ── 从 PLC 变量导入 ──
    private string _plcDeviceName = string.Empty;
    private string _importNameFilter = string.Empty;
    private readonly ObservableCollection<string> _controllerTags = new();

    public HmiViewModel() : this(App.MainVm) { }

    public HmiViewModel(MainViewModel main)
    {
        _main = main;
        ListCmd = new RelayCommand(() => ListAsync(), () => !IsBusy);
        ListHmiTagsCmd = new RelayCommand(() => ListHmiTagsAsync(), () => !IsBusy);
        CreateHmiTagCmd = new RelayCommand(() => CreateHmiTagAsync(),
            () => !IsBusy && !string.IsNullOrWhiteSpace(NewHmiTagName));
        DeleteHmiTagCmd = new RelayCommand(() => DeleteHmiTagAsync(),
            () => !IsBusy && !string.IsNullOrWhiteSpace(SelectedHmiTag));
        PreviewPlcTagsCmd = new RelayCommand(() => PreviewPlcTagsAsync(), () => !IsBusy);
        ImportFromPlcCmd = new RelayCommand(() => ImportFromPlcAsync(),
            () => !IsBusy && !string.IsNullOrWhiteSpace(HmiTableName));
        OpenUnifiedCmd = new RelayCommand(() => _main.ShowDialogWithMask(new BaseDialog("HMI Unified 与扩展", new HmiUnifiedView(), 880, 640)));
    }

    public string DeviceName { get => _deviceName; set => Set(ref _deviceName, value); }
    /// <summary>设备名下拉数据源（共享自 HardwareViewModel.Devices）。</summary>
    public ObservableCollection<string> Devices => _main.HardwareVm.Devices;

    /// <summary>去除设备名中的 [型号] 后缀，用于传递给工具。</summary>
    private string CleanDeviceName =>
        (string.IsNullOrWhiteSpace(DeviceName) ? _main.SelectedPlc : DeviceName.Split('[')[0].Trim()) ?? string.Empty;

    /// <summary>去除 PLC 设备名中的 [型号] 后缀。</summary>
    private string CleanPlcDeviceName =>
        (string.IsNullOrWhiteSpace(PlcDeviceName) ? _main.SelectedPlc : PlcDeviceName.Split('[')[0].Trim()) ?? string.Empty;

    public string HmiTableName { get => _hmiTableName; set => Set(ref _hmiTableName, value); }
    public string NewHmiTagName { get => _newHmiTagName; set { if (Set(ref _newHmiTagName, value)) CreateHmiTagCmd.RaiseCanExecuteChanged(); } }
    public string NewHmiTagDataType { get => _newHmiTagDataType; set => Set(ref _newHmiTagDataType, value); }
    public string NewHmiTagComment { get => _newHmiTagComment; set => Set(ref _newHmiTagComment, value); }
    public ObservableCollection<string> HmiTagTables => _hmiTagTables;
    public string? SelectedHmiTagTable
    {
        get => _selectedHmiTagTable;
        set { if (Set(ref _selectedHmiTagTable, value)) ListHmiTagsCmd.RaiseCanExecuteChanged(); }
    }
    public ObservableCollection<string> HmiTagList => _hmiTagList;
    public string? SelectedHmiTag
    {
        get => _selectedHmiTag;
        set
        {
            if (!Set(ref _selectedHmiTag, value)) return;
            DeleteHmiTagCmd.RaiseCanExecuteChanged();
            if (!string.IsNullOrWhiteSpace(value))
                NewHmiTagName = value;
        }
    }

    public ObservableCollection<string> Screens => _screens;
    public string? SelectedScreen
    {
        get => _selectedScreen;
        set => Set(ref _selectedScreen, value);
    }

    // ── 从 PLC 变量导入 ──
    public string PlcDeviceName { get => _plcDeviceName; set => Set(ref _plcDeviceName, value); }
    public string ImportNameFilter { get => _importNameFilter; set => Set(ref _importNameFilter, value); }
    public ObservableCollection<string> ControllerTags => _controllerTags;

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
            ListCmd.RaiseCanExecuteChanged();
            ListHmiTagsCmd.RaiseCanExecuteChanged();
            CreateHmiTagCmd.RaiseCanExecuteChanged();
            DeleteHmiTagCmd.RaiseCanExecuteChanged();
            PreviewPlcTagsCmd.RaiseCanExecuteChanged();
            ImportFromPlcCmd.RaiseCanExecuteChanged();
        }
    }

    public RelayCommand ListCmd { get; }
    public RelayCommand ListHmiTagsCmd { get; }
    public RelayCommand CreateHmiTagCmd { get; }
    public RelayCommand DeleteHmiTagCmd { get; }
    public RelayCommand PreviewPlcTagsCmd { get; }
    public RelayCommand ImportFromPlcCmd { get; }
    public RelayCommand OpenUnifiedCmd { get; }

    private async Task ListAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            var args = new Dictionary<string, object?>();
            if (!string.IsNullOrWhiteSpace(DeviceName))
                args["deviceName"] = CleanDeviceName;
            var (text, _) = await _main.RunAsync("tia_list_hmi_screens", args, "列出 HMI 画面");
            Results = text;
            _screens.Clear();
            foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
            {
                var t = line.Trim();
                if (t.StartsWith("- "))
                    _screens.Add(t.Substring(2));
            }
        }
        finally { IsBusy = false; }
    }

    // ---------------------------------------------------------------------
    // HMI 变量（WinCC 变量）：列出变量表与变量、创建/删除变量
    // ---------------------------------------------------------------------

    private async Task ListHmiTagsAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            await ListHmiTagsCoreAsync();
        }
        finally { IsBusy = false; }
    }

    /// <summary>实际执行 HMI 变量列表刷新，不含 IsBusy 保护，供已持有 IsBusy 的操作（创建/删除/导入）内部调用。</summary>
    private async Task ListHmiTagsCoreAsync()
    {
        var args = new Dictionary<string, object?>();
        if (!string.IsNullOrWhiteSpace(DeviceName))
            args["deviceName"] = CleanDeviceName;
        var (text, _) = await _main.RunAsync("tia_list_hmi_tags", args, "列出 HMI 变量");
        Results = text;
        _hmiTagTables.Clear();
        _hmiTagList.Clear();
        foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
        {
            var t = line.Trim();
            if (t.StartsWith("- "))
                _hmiTagTables.Add(t.Substring(2));
            else if (t.StartsWith("    · "))
                _hmiTagList.Add(t.Substring(6));
        }
    }

    private async Task CreateHmiTagAsync()
    {
        if (IsBusy || string.IsNullOrWhiteSpace(NewHmiTagName)) return;
        IsBusy = true;
        try
        {
            var args = new Dictionary<string, object?>
            {
                ["tableName"] = HmiTableName.Trim(),
                ["tagName"] = NewHmiTagName.Trim()
            };
            if (!string.IsNullOrWhiteSpace(DeviceName))
                args["deviceName"] = CleanDeviceName;
            if (!string.IsNullOrWhiteSpace(NewHmiTagDataType))
                args["dataType"] = NewHmiTagDataType.Trim();
            if (!string.IsNullOrWhiteSpace(NewHmiTagComment))
                args["comment"] = NewHmiTagComment.Trim();
            var (text, _) = await _main.RunAsync("tia_create_hmi_tag", args, "创建 HMI 变量 " + NewHmiTagName.Trim());
            Results = text;
            await ListHmiTagsCoreAsync();
        }
        finally { IsBusy = false; }
    }

    private async Task DeleteHmiTagAsync()
    {
        if (IsBusy || string.IsNullOrWhiteSpace(SelectedHmiTag)) return;
        IsBusy = true;
        try
        {
            var args = new Dictionary<string, object?>
            {
                ["tableName"] = HmiTableName.Trim(),
                ["tagName"] = SelectedHmiTag
            };
            if (!string.IsNullOrWhiteSpace(DeviceName))
                args["deviceName"] = CleanDeviceName;
            var (text, _) = await _main.RunAsync("tia_delete_hmi_tag", args, "删除 HMI 变量 " + SelectedHmiTag);
            Results = text;
            await ListHmiTagsCoreAsync();
        }
        finally { IsBusy = false; }
    }

    // ---------------------------------------------------------------------
    // 从 PLC 变量导入为 HMI 外部变量
    // ---------------------------------------------------------------------

    private async Task PreviewPlcTagsAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            var args = new Dictionary<string, object?>();
            if (!string.IsNullOrWhiteSpace(DeviceName))
                args["hmiDeviceName"] = CleanDeviceName;
            if (!string.IsNullOrWhiteSpace(PlcDeviceName))
                args["plcDeviceName"] = CleanPlcDeviceName;
            var (text, _) = await _main.RunAsync("tia_list_plc_controller_tags", args, "预览 PLC 可引用变量");
            Results = text;
            _controllerTags.Clear();
            foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
            {
                var t = line.Trim();
                if (t.StartsWith("    · "))
                    _controllerTags.Add(t.Substring(6));
            }
        }
        finally { IsBusy = false; }
    }

    private async Task ImportFromPlcAsync()
    {
        if (IsBusy || string.IsNullOrWhiteSpace(HmiTableName)) return;
        IsBusy = true;
        try
        {
            var args = new Dictionary<string, object?>
            {
                ["tableName"] = HmiTableName.Trim()
            };
            if (!string.IsNullOrWhiteSpace(DeviceName))
                args["hmiDeviceName"] = CleanDeviceName;
            if (!string.IsNullOrWhiteSpace(PlcDeviceName))
                args["plcDeviceName"] = CleanPlcDeviceName;
            if (!string.IsNullOrWhiteSpace(ImportNameFilter))
                args["nameFilter"] = ImportNameFilter.Trim();
            var (text, _) = await _main.RunAsync("tia_import_hmi_tags_from_plc", args, "从 PLC 变量导入 HMI 变量");
            Results = text;
            await ListHmiTagsCoreAsync();
        }
        finally { IsBusy = false; }
    }
}
