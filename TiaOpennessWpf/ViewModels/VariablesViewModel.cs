using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using TiaOpennessWpf.Models;
using TiaOpennessWpf.Services;

namespace TiaOpennessWpf.ViewModels;

/// <summary>
/// PLC 变量 页面视图模型：左右分栏（左列表 / 右编辑），与 UDT 页面一致的操作模式。
/// 点击变量表名 → 从 TIA 加载该表所有变量到右侧编辑区，可修改后保存或新增。
/// </summary>
public sealed class VariablesViewModel : ViewModelBase
{
    private readonly MainViewModel _main;
    private bool _isBusy;
    private string _tagTableName = "";
    private TagRow? _selectedTag;
    private string? _selectedTagTable;
    private bool _isEditMode;

    // 变量行解析正则（提为 static readonly，避免每次加载变量表重复编译）。格式: - Name [DataType] @ Address // Comment
    private static readonly Regex TagLineRegex = new(
        @"^-\s+(\S+)" +
        @"(?:\s*\[([^\]]*)\])?" +
        @"(?:\s*@\s*(\S+))?" +
        @"(?:\s*//\s*(.*))?" +
        @"\s*$",
        RegexOptions.Compiled);

    // 常量行解析正则（提为 static readonly）。格式: - Name [DataType] = Value // Comment
    private static readonly Regex ConstantLineRegex = new(
        @"^-\s+(\S+)" +
        @"(?:\s*\[([^\]]*)\])?" +
        @"(?:\s*=\s*(\S*))?" +
        @"(?:\s*//\s*(.*))?" +
        @"\s*$",
        RegexOptions.Compiled);

    public VariablesViewModel() : this(App.MainVm) { }

    public VariablesViewModel(MainViewModel main)
    {
        _main = main;

        AddRowCmd = new RelayCommand(AddRow, () => !IsBusy);
        RemoveRowCmd = new RelayCommand(RemoveSelected, () => SelectedTag != null);
        NewCmd = new RelayCommand(NewTable, () => !IsBusy);
        SaveCmd = new RelayCommand(() => SaveAsync(), () => !IsBusy && !string.IsNullOrWhiteSpace(TagTableName));
        ListTablesCmd = new RelayCommand(() => ListTablesAsync(), () => !IsBusy);
        ReloadTableCmd = new RelayCommand<string>(name => LoadTableAsync(name!), name => !IsBusy && !string.IsNullOrWhiteSpace(name));
        DeleteTableCmd = new RelayCommand(() => DeleteSelectedTableAsync(), () => !IsBusy && !string.IsNullOrWhiteSpace(SelectedTagTable));

        // 常量
        CreateConstantsCmd = new RelayCommand(() => CreateConstantsAsync(), () => !IsBusy && !string.IsNullOrWhiteSpace(TagTableName));
        AddConstantRowCmd = new RelayCommand(AddConstantRow, () => !IsBusy);
        RemoveConstantRowCmd = new RelayCommand(RemoveSelectedConstant, () => !IsBusy && SelectedConstant != null);

        // 默认填两行示例
        Tags.Add(new TagRow { Name = "Start", DataType = "Bool", Address = "M0.0", Comment = "启动" });
        Tags.Add(new TagRow { Name = "Speed", DataType = "Real", Address = "MD10", Comment = "速度设定" });

        // 启动时自动列出已有变量表（仅在 MCP 已连接时，避免未连接时弹警告打扰用户）
        if (_main.IsMcpRunning)
            _ = ListTablesAsync();
    }

    // ── 属性 ──

    /// <summary>主视图模型（供空状态绑定连接状态与“去连接”命令）。</summary>
    public MainViewModel Main => _main;

    /// <summary>当前编辑的变量表名。</summary>
    public string TagTableName
    {
        get => _tagTableName;
        set
        {
            if (Set(ref _tagTableName, value))
            {
                SaveCmd.RaiseCanExecuteChanged();
                OnPropertyChanged(nameof(EditorHeader));
            }
        }
    }

    /// <summary>是否处于编辑已有表模式。</summary>
    public bool IsEditMode
    {
        get => _isEditMode;
        private set
        {
            if (!Set(ref _isEditMode, value)) return;
            OnPropertyChanged(nameof(SaveButtonText));
            OnPropertyChanged(nameof(EditorHeader));
        }
    }

    public string SaveButtonText => IsEditMode ? "保存变量" : "创建变量";
    public string EditorHeader => IsEditMode ? $"编辑变量表：{TagTableName}" : "创建变量表";

    /// <summary>当前选中的变量表名（来自左侧列表点击）。</summary>
    public string? SelectedTagTable
    {
        get => _selectedTagTable;
        private set
        {
            Set(ref _selectedTagTable, value);
            DeleteTableCmd.RaiseCanExecuteChanged();
        }
    }

    public ObservableCollection<TagRow> Tags { get; } = new();
    public ObservableCollection<string> TagTables { get; } = new();

    /// <summary>数据类型下拉选项（基本类型 + 已有 UDT）。</summary>
    public ObservableCollection<string> AvailableTypes { get; } = new()
    {
        "Bool", "Byte", "Word", "DWord", "LWord",
        "SInt", "Int", "DInt", "LInt",
        "USInt", "UInt", "UDInt", "ULInt",
        "Real", "LReal",
        "Time", "LTime", "S5Time",
        "Date", "TimeOfDay", "DateTime", "DTL",
        "Char", "WChar",
        "String", "String[20]", "String[50]", "String[254]",
        "WString", "WString[254]",
    };

    public TagRow? SelectedTag
    {
        get => _selectedTag;
        set { if (Set(ref _selectedTag, value)) RemoveRowCmd.RaiseCanExecuteChanged(); }
    }

    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (!Set(ref _isBusy, value)) return;
            AddRowCmd.RaiseCanExecuteChanged();
            RemoveRowCmd.RaiseCanExecuteChanged();
            NewCmd.RaiseCanExecuteChanged();
            SaveCmd.RaiseCanExecuteChanged();
            ListTablesCmd.RaiseCanExecuteChanged();
            ReloadTableCmd.RaiseCanExecuteChanged();
            DeleteTableCmd.RaiseCanExecuteChanged();
            CreateConstantsCmd.RaiseCanExecuteChanged();
            AddConstantRowCmd.RaiseCanExecuteChanged();
            RemoveConstantRowCmd.RaiseCanExecuteChanged();
        }
    }

    // ── 常量属性 ──

    public ObservableCollection<ConstantRow> Constants { get; } = new();
    private ConstantRow? _selectedConstant;
    public ConstantRow? SelectedConstant
    {
        get => _selectedConstant;
        set { if (Set(ref _selectedConstant, value)) RemoveConstantRowCmd.RaiseCanExecuteChanged(); }
    }

    // ── 命令 ──

    public RelayCommand AddRowCmd { get; }
    public RelayCommand RemoveRowCmd { get; }
    public RelayCommand NewCmd { get; }
    public RelayCommand SaveCmd { get; }
    public RelayCommand ListTablesCmd { get; }
    public RelayCommand<string> ReloadTableCmd { get; }
    public RelayCommand DeleteTableCmd { get; }
    public RelayCommand CreateConstantsCmd { get; }
    public RelayCommand AddConstantRowCmd { get; }
    public RelayCommand RemoveConstantRowCmd { get; }

    // ── 成员表格操作 ──

    private void AddRow()
    {
        var row = new TagRow();
        Tags.Add(row);
        SelectedTag = row;
    }

    private void RemoveSelected()
    {
        if (SelectedTag != null)
            Tags.Remove(SelectedTag!);
    }

    /// <summary>新建：清空编辑区，退出编辑模式。</summary>
    private void NewTable()
    {
        SelectedTagTable = null;
        Tags.Clear();
        Constants.Clear();
        TagTableName = "";
        IsEditMode = false;
        SelectedTag = null;
        SelectedConstant = null;
        RemoveRowCmd.RaiseCanExecuteChanged();
        RemoveConstantRowCmd.RaiseCanExecuteChanged();
        DeleteTableCmd.RaiseCanExecuteChanged();
        SaveCmd.RaiseCanExecuteChanged();
        _main.Notify.Info("已清空，填写表名和变量后点「创建变量」。", "新建变量表");
    }

    // ── MCP 调用 ──

    /// <summary>列出项目中所有变量表，填充左侧列表。</summary>
    private async Task ListTablesAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            var (text, _) = await _main.RunAsync("tia_list_tag_tables", new(), "列出变量表");
            TagTables.Clear();
            foreach (var raw in (text ?? "").Replace("\r\n", "\n").Split('\n'))
            {
                var s = raw.Trim();
                if (s.StartsWith("- "))
                    TagTables.Add(s.Substring(2));
            }
        }
        finally { IsBusy = false; }
    }

    /// <summary>点击变量表名 → 从 TIA 读取该表所有变量和常量，载入右侧编辑区。</summary>
    private async Task LoadTableAsync(string tableName)
    {
        SelectedTagTable = tableName;
        TagTableName = tableName;
        IsBusy = true;
        try
        {
            // 1. 加载变量
            var (text, err) = await _main.RunAsync("tia_list_tags",
                new() { ["tableName"] = tableName }, "读取变量表 " + tableName);
            if (!err)
            {
                Tags.Clear();
                foreach (var line in (text ?? "").Replace("\r\n", "\n").Split('\n'))
                {
                    var m = TagLineRegex.Match(line);
                    if (!m.Success) continue;
                    Tags.Add(new TagRow
                    {
                        Name = m.Groups[1].Value.Trim(),
                        DataType = m.Groups[2].Value.Trim(),
                        Address = m.Groups[3].Value.Trim(),
                        Comment = m.Groups[4].Value.Trim(),
                    });
                }
            }

            // 2. 加载常量
            var (constText, constErr) = await _main.RunAsync("tia_list_constants",
                new() { ["tableName"] = tableName }, "读取常量 " + tableName);
            Constants.Clear();
            if (!constErr)
            {
                // 解析格式: - Name  [DataType]  = Value  // Comment
                foreach (var line in (constText ?? "").Replace("\r\n", "\n").Split('\n'))
                {
                    var m = ConstantLineRegex.Match(line);
                    if (!m.Success) continue;
                    Constants.Add(new ConstantRow
                    {
                        Name = m.Groups[1].Value.Trim(),
                        DataType = m.Groups[2].Value.Trim(),
                        Value = m.Groups[3].Value.Trim(),
                        Comment = m.Groups[4].Value.Trim(),
                    });
                }
            }

            IsEditMode = true;
        }
        finally { IsBusy = false; }
    }

    /// <summary>保存：先确保变量表存在（不存在则创建），再逐个写入变量。</summary>
    private async Task SaveAsync()
    {
        if (string.IsNullOrWhiteSpace(TagTableName))
        {
            _main.Notify.Warning("请先填写变量表名称。");
            return;
        }
        IsBusy = true;
        try
        {
            // 无论新建还是编辑，都先确保变量表存在
            // 如果表已存在，Create 会报错，但后续建变量仍可正常执行
            var (_, createErr) = await _main.RunAsync("tia_create_tag_table",
                new() { ["tableName"] = TagTableName }, "确保变量表 " + TagTableName);
            // createErr=true 且非「已存在」类错误时（如 PLC 未连接），后续建变量也会失败，
            // 让 tag 创建环节自然报错即可，无需在此中断

            // 创建所有变量
            int ok = 0;
            foreach (var r in Tags)
            {
                if (string.IsNullOrWhiteSpace(r.Name) || string.IsNullOrWhiteSpace(r.DataType))
                    continue;
                var (text, err) = await _main.RunAsync("tia_create_tag",
                    new()
                    {
                        ["tableName"] = TagTableName,
                        ["tagName"] = r.Name,
                        ["dataType"] = r.DataType,
                        ["address"] = r.Address ?? "",
                        ["defaultValue"] = r.DefaultValue ?? "",
                        ["comment"] = r.Comment ?? "",
                    }, "建变量 " + r.Name);
                if (!err) ok++;
            }

            _main.Notify.Success(IsEditMode
                ? $"变量表「{TagTableName}」已保存（{ok} 个变量）"
                : $"变量表「{TagTableName}」创建成功（{ok} 个变量）");

            // 刷新左侧列表
            if (!TagTables.Contains(TagTableName))
                TagTables.Add(TagTableName);
            SelectedTagTable = TagTableName;
            IsEditMode = true;
        }
        finally { IsBusy = false; }
    }

    /// <summary>删除当前选中的变量表。</summary>
    private async Task DeleteSelectedTableAsync()
    {
        var target = SelectedTagTable;
        if (string.IsNullOrWhiteSpace(target)) return;
        var result = Views.FluentMessageBox.Show(
            $"确定删除变量表「{target}」吗？\n\n此操作不可恢复，建议先在「版本控制」页创建快照。",
            "删除确认", Services.NotifySeverity.Warning, Views.FluentMessageBox.Buttons.YesNo);
        if (result != MessageBoxResult.Yes) return;

        IsBusy = true;
        try
        {
            var (delText, err) = await _main.RunAsync("tia_delete_tag_table",
                new() { ["tableName"] = target! }, "删除变量表 " + target);
            if (!err)
            {
                _main.Notify.Success($"变量表「{target}」已删除");
                TagTables.Remove(target!);
                if (IsEditMode && string.Equals(TagTableName, target, StringComparison.Ordinal))
                    NewTable();
            }
        }
        finally { IsBusy = false; }
    }

    // ── 常量操作 ──

    private void AddConstantRow()
    {
        var row = new ConstantRow();
        Constants.Add(row);
        SelectedConstant = row;
    }

    private void RemoveSelectedConstant()
    {
        if (SelectedConstant != null)
            Constants.Remove(SelectedConstant!);
    }

    private async Task CreateConstantsAsync()
    {
        if (string.IsNullOrWhiteSpace(TagTableName))
        {
            _main.Notify.Warning("请先填写变量表名称。");
            return;
        }
        IsBusy = true;
        try
        {
            // 确保表存在
            var (tblText, tblErr) = await _main.RunAsync("tia_create_tag_table",
                new() { ["tableName"] = TagTableName }, "确保变量表 " + TagTableName);

            int ok = 0;
            foreach (var c in Constants)
            {
                if (string.IsNullOrWhiteSpace(c.Name) || string.IsNullOrWhiteSpace(c.DataType))
                    continue;
                var (rsp, err) = await _main.RunAsync("tia_create_plc_constant",
                    new()
                    {
                        ["tableName"] = TagTableName,
                        ["constantName"] = c.Name,
                        ["dataType"] = c.DataType,
                        ["value"] = c.Value ?? "",
                        ["comment"] = c.Comment ?? "",
                    }, "建常量 " + c.Name);
                if (!err) ok++;
            }
            _main.Notify.Success($"已写入 {ok} 个常量到表「{TagTableName}」");
        }
        finally { IsBusy = false; }
    }
}
