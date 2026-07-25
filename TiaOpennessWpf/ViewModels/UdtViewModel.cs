using System.Collections.ObjectModel;
using System.Text;

namespace TiaOpennessWpf.ViewModels;

/// <summary>
/// 数据类型 (UDT) 页面视图模型：表格化配置成员 → 自动生成 SCL → 创建到 TIA。
/// 列出 / 删除保持文本交互不变。
/// </summary>
public sealed class UdtViewModel : ViewModelBase
{
    private readonly MainViewModel _main;

    private string _name = "MyType";
    private string _version = "0.1";
    private string _deleteName = string.Empty;
    private string _results = "点「列出 UDT」查看当前 PLC 软件下的所有用户数据类型。";
    private bool _isBusy;
    private string _generatedScl = string.Empty;
    private UdtMember? _selectedMember;
    private string? _selectedUdt;
    private bool _isEditMode;

    public UdtViewModel() : this(App.MainVm) { }

    public UdtViewModel(MainViewModel main)
    {
        _main = main;

        CreateCmd = new RelayCommand(() => CreateAsync(), () => !IsBusy && Members.Count > 0 && !string.IsNullOrWhiteSpace(Name));
        ListCmd = new RelayCommand(() => ListAsync(), () => !IsBusy);
        DeleteCmd = new RelayCommand(() => DeleteAsync(), () => !IsBusy && !string.IsNullOrWhiteSpace(DeleteName));
        AddMemberCmd = new RelayCommand(AddMember, () => !IsBusy);
        RemoveMemberCmd = new RelayCommand(RemoveMember, () => !IsBusy && SelectedMember != null);
        ClearCmd = new RelayCommand(ClearMembers, () => !IsBusy && Members.Count > 0);
        RefreshTypesCmd = new RelayCommand(() => RefreshUserTypesAsync(), () => !IsBusy);
        NewCmd = new RelayCommand(NewUdt, () => !IsBusy);
        DeleteSelectedCmd = new RelayCommand(() => DeleteSelectedAsync(), () => !IsBusy && !string.IsNullOrWhiteSpace(SelectedUdt));
        // 点击列表项（含重复点击同一个） → 强制从 TIA 重新加载详情
        ReloadUdtCmd = new RelayCommand<string>(name => LoadUdtAsync(name!), name => !IsBusy && !string.IsNullOrWhiteSpace(name));

        // 初始化基本类型下拉选项
        foreach (var t in BasicTypes) AvailableTypes.Add(t);

        // 默认塞两个示例成员，让用户一看就懂
        Members.Add(new UdtMember { Name = "Cmd", DataType = "Bool", Comment = "命令" });
        Members.Add(new UdtMember { Name = "Speed", DataType = "Real", Comment = "速度给定" });

        // 订阅成员变化 → 刷新 SCL 预览
        Members.CollectionChanged += (_, _) => RebuildScl();
        foreach (var m in Members) m.PropertyChanged += OnMemberPropertyChanged;

        RebuildScl();

        // 异步拉取已有 UDT 加入下拉（失败静默，基本类型仍可用）
        if (_main.IsMcpRunning) _ = RefreshUserTypesAsync();
        // 启动时自动列出已有 UDT，填充可选列表
        if (_main.IsMcpRunning) _ = ListAsync();
    }

    // ── 属性 ──

    /// <summary>主视图模型（供空状态绑定连接状态与“去连接”命令）。</summary>
    public MainViewModel Main => _main;

    public string Name
    {
        get => _name;
        set { if (Set(ref _name, value)) { CreateCmd.RaiseCanExecuteChanged(); RebuildScl(); OnPropertyChanged(nameof(EditorHeader)); } }
    }

    public string Version
    {
        get => _version;
        set { if (Set(ref _version, value)) RebuildScl(); }
    }

    public string DeleteName
    {
        get => _deleteName;
        set { if (Set(ref _deleteName, value)) DeleteCmd.RaiseCanExecuteChanged(); }
    }

    /// <summary>当前在列表中选中的 UDT 名称，选中即加载其成员到上方编辑区。</summary>
    public string? SelectedUdt
    {
        get => _selectedUdt;
        set
        {
            if (!Set(ref _selectedUdt, value)) return;
            DeleteSelectedCmd.RaiseCanExecuteChanged();
            if (!string.IsNullOrWhiteSpace(value))
                _ = LoadUdtAsync(value!);
        }
    }

    /// <summary>是否处于「编辑已有 UDT」模式（用于切换按钮文案/提示）。</summary>
    public bool IsEditMode
    {
        get => _isEditMode;
        private set
        {
            if (!Set(ref _isEditMode, value)) return;
            OnPropertyChanged(nameof(CreateButtonText));
            OnPropertyChanged(nameof(EditorHeader));
        }
    }

    /// <summary>创建按钮文案：编辑模式显示「保存修改」，否则「创建 UDT」。</summary>
    public string CreateButtonText => IsEditMode ? "保存修改" : "创建 UDT";

    /// <summary>编辑区标题：随模式变化。</summary>
    public string EditorHeader => IsEditMode ? $"编辑 UDT：{Name}" : "创建 UDT";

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
            CreateCmd.RaiseCanExecuteChanged();
            ListCmd.RaiseCanExecuteChanged();
            DeleteCmd.RaiseCanExecuteChanged();
            AddMemberCmd.RaiseCanExecuteChanged();
            RemoveMemberCmd.RaiseCanExecuteChanged();
            ClearCmd.RaiseCanExecuteChanged();
            RefreshTypesCmd.RaiseCanExecuteChanged();
            NewCmd.RaiseCanExecuteChanged();
            DeleteSelectedCmd.RaiseCanExecuteChanged();
        }
    }

    /// <summary>根据表格自动生成的 SCL 源码（只读预览，用户不直接编辑）。</summary>
    public string GeneratedScl
    {
        get => _generatedScl;
        private set => Set(ref _generatedScl, value);
    }

    /// <summary>成员表格数据源。</summary>
    public ObservableCollection<UdtMember> Members { get; } = new();

    /// <summary>当前选中的成员（用于删除行）。</summary>
    public UdtMember? SelectedMember
    {
        get => _selectedMember;
        set { if (Set(ref _selectedMember, value)) RemoveMemberCmd.RaiseCanExecuteChanged(); }
    }

    /// <summary>数据类型下拉选项（基本类型 + 已有 UDT）。</summary>
    public ObservableCollection<string> AvailableTypes { get; } = new();

    /// <summary>项目中已有的 UDT 名称列表（供选择加载编辑）。</summary>
    public ObservableCollection<string> Udts { get; } = new();

    // ── 命令 ──

    public RelayCommand CreateCmd { get; }
    public RelayCommand ListCmd { get; }
    public RelayCommand DeleteCmd { get; }
    public RelayCommand AddMemberCmd { get; }
    public RelayCommand RemoveMemberCmd { get; }
    public RelayCommand ClearCmd { get; }
    public RelayCommand RefreshTypesCmd { get; }
    public RelayCommand NewCmd { get; }
    public RelayCommand DeleteSelectedCmd { get; }
    /// <summary>点击列表中某个 UDT 名 → 强制从 TIA 重新加载其成员到编辑区。</summary>
    public RelayCommand<string> ReloadUdtCmd { get; }

    // ── 基本类型清单 ──

    /// <summary>
    /// TIA Portal S7-1200/1500 全部基本数据类型（System Data Types）。
    /// 按功能分组排列，覆盖 PLC 编程中所有合法的数据类型。
    /// 字符串类型附带常用长度快捷项；也可手动输入任意长度如 String[128]。
    /// </summary>
    private static readonly string[] BasicTypes = new[]
    {
        // ── 位 ──
        "Bool",
        // ── 位串（整字节整数，可按位访问）──
        "Byte", "Word", "DWord", "LWord",
        // ── 有符号整数 ──
        "SInt", "Int", "DInt", "LInt",
        // ── 无符号整数 ──
        "USInt", "UInt", "UDInt", "ULInt",
        // ── 浮点数 ──
        "Real", "LReal",
        // ── 时间 / 持续时间 ──
        "Time", "LTime", "S5Time",
        // ── 日期 / 时间 ──
        "Date", "TimeOfDay", "LTod", "DateTime", "DT", "DTL", "LDT",
        // ── 字符 ──
        "Char", "WChar",
        // ── 字符串（String = ANSI，WString = Unicode）──
        "String", "String[10]", "String[20]", "String[32]", "String[50]", "String[80]",
        "String[100]", "String[128]", "String[200]", "String[254]",
        "WString", "WString[10]", "WString[20]", "WString[50]", "WString[100]", "WString[254]",
        // ── 硬件 / 系统类型 ──
        "HWAny", "HWIdentification", "HWIOSystem", "HWDP", "HWInterface", "HWDiagnostic",
        // ── 通用 / 指针 ──
        "Any", "Pointer", "Void",
    };

    // ── 成员表格操作 ──

    private void AddMember()
    {
        var m = new UdtMember { Name = "Member_" + (Members.Count + 1), DataType = "Bool" };
        m.PropertyChanged += OnMemberPropertyChanged;
        Members.Add(m);
        SelectedMember = m;
        CreateCmd.RaiseCanExecuteChanged();
        RebuildScl();
    }

    private void RemoveMember()
    {
        if (SelectedMember == null) return;
        SelectedMember.PropertyChanged -= OnMemberPropertyChanged;
        Members.Remove(SelectedMember);
        SelectedMember = Members.LastOrDefault();
        CreateCmd.RaiseCanExecuteChanged();
        RebuildScl();
    }

    private void ClearMembers()
    {
        foreach (var m in Members) m.PropertyChanged -= OnMemberPropertyChanged;
        Members.Clear();
        CreateCmd.RaiseCanExecuteChanged();
        RebuildScl();
    }

    /// <summary>拉取当前 PLC 已有 UDT，追加到下拉选项（支持嵌套引用，如成员类型选另一个 UDT）。</summary>
    private async Task RefreshUserTypesAsync()
    {
        try
        {
            var (text, err) = await _main.RunAsync("tia_list_udts", new(), "刷新 UDT 类型列表");
            if (err) return;
            // 解析返回的 UDT 名（每行一个，可能带前缀 - 或空白）
            foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
            {
                var name = raw.Trim().TrimStart('-', ' ', '•', '\t');
                if (string.IsNullOrWhiteSpace(name)) continue;
                if (name.Contains("数据类型") || name.Contains("未找到") || name.Contains("UDT")) continue;
                if (!AvailableTypes.Contains(name))
                    AvailableTypes.Add(name);
            }
        }
        catch { /* 拉取失败不影响基本类型使用 */ }
    }

    // ── SCL 生成 ──

    /// <summary>遍历成员表格，生成完整 SCL TYPE 源码。</summary>
    private void OnMemberPropertyChanged(object? _, System.ComponentModel.PropertyChangedEventArgs __) => RebuildScl();

    private void RebuildScl()
    {
        if (Members.Count == 0)
        {
            GeneratedScl = "(添加成员后将自动生成 SCL 源码)";
            return;
        }

        var sb = new StringBuilder();
        sb.AppendLine($"TYPE \"{QuoteIfNeeded(Name)}\"");
        sb.AppendLine($"VERSION : {(string.IsNullOrWhiteSpace(Version) ? "0.1" : Version)}");
        sb.AppendLine("  STRUCT");
        foreach (var m in Members)
        {
            if (string.IsNullOrWhiteSpace(m.Name)) continue;
            var line = "    " + QuoteIfNeeded(m.Name.Trim()) + " : ";
            // 数组优先：Array[<size>] of <类型>
            if (!string.IsNullOrWhiteSpace(m.ArraySize))
                line += $"Array[{NormalizeArraySize(m.ArraySize.Trim())}] of {TypeOf(m.DataType.Trim())}";
            else
                line += TypeOf(m.DataType.Trim());
            // 初始值（仅非数组、非字符串的标量才加 := ）
            if (!string.IsNullOrWhiteSpace(m.InitialValue) && string.IsNullOrWhiteSpace(m.ArraySize)
                && !m.DataType.StartsWith("String", StringComparison.OrdinalIgnoreCase))
            {
                line += " := " + m.InitialValue.Trim();
            }
            line += ";";
            // 行注释
            if (!string.IsNullOrWhiteSpace(m.Comment))
                line += "   // " + m.Comment.Trim();
            sb.AppendLine(line);
        }
        sb.AppendLine("  END_STRUCT;");
        sb.Append("END_TYPE");
        GeneratedScl = sb.ToString();
    }

    /// <summary>成员名含特殊字符或关键字时加引号（SCL 规范）。</summary>
    private static string QuoteIfNeeded(string name)
    {
        if (string.IsNullOrEmpty(name)) return name;
        // 含空格/中文/特殊符号，或全数字开头，加引号
        bool needQuote = name.Any(c => !char.IsLetterOrDigit(c) && c != '_')
                         || char.IsDigit(name[0]);
        return needQuote ? "\"" + name + "\"" : name;
    }

    /// <summary>数据类型展示（字符串类型原样保留中括号）。</summary>
    private static string TypeOf(string dataType) => dataType;

    /// <summary>规范化数组大小：纯数字 N → "0..N-1"；已含 .. 原样。</summary>
    private static string NormalizeArraySize(string size)
    {
        if (size.Contains("..")) return size;
        if (int.TryParse(size, out var n)) return $"0..{Math.Max(0, n - 1)}";
        return size;
    }

    // ── 创建/列出/删除（调 MCP 工具）──

    private async Task CreateAsync()
    {
        if (Members.Count == 0 || string.IsNullOrWhiteSpace(Name))
        {
            _main.Notify.Warning("请填写 UDT 名称并至少添加一个成员。");
            return;
        }
        var scl = GeneratedScl;
        if (string.IsNullOrWhiteSpace(scl) || scl.StartsWith("("))
        {
            _main.Notify.Warning("SCL 源码为空，请先添加成员。");
            return;
        }

        IsBusy = true;
        try
        {
            var (text, err) = await _main.RunAsync("tia_create_udt",
                new() { ["name"] = Name, ["sclSource"] = scl }, "创建 UDT " + Name);
            Results = text;
            if (!err)
            {
                _main.Notify.Success(IsEditMode
                    ? $"UDT「{Name}」已保存（{Members.Count} 个成员）"
                    : $"UDT「{Name}」创建成功（{Members.Count} 个成员）");
                // 创建/保存后刷新下拉与列表，让用户能立即在别处引用/再次选中
                if (!AvailableTypes.Contains(Name)) AvailableTypes.Add(Name);
                if (!Udts.Contains(Name)) Udts.Add(Name);
                IsEditMode = true;
                Set(ref _selectedUdt, Name, nameof(SelectedUdt));
                DeleteSelectedCmd.RaiseCanExecuteChanged();
            }
        }
        finally { IsBusy = false; }
    }

    private async Task ListAsync()
    {
        IsBusy = true;
        try
        {
            var (text, err) = await _main.RunAsync("tia_list_udts", new(), "列出 UDT");
            Results = text;
            if (!err)
            {
                var prevSelection = SelectedUdt;
                ParseUdtNames(text);
                // 刷新后：即使选中项没变（比如只有一个 UDT），也强制从 TIA 重新加载内容
                // 解决：在 TIA 里改了 UDT → 点刷新 → 列表项没变 → 内容不更新的问题
                if (!string.IsNullOrWhiteSpace(prevSelection) && Udts.Contains(prevSelection))
                {
                    // Set 可能因值相同而返回 false（不触发 setter），所以直接手动加载
                    // 已持有 IsBusy，调用无保护的 Core 方法避免被重入守卫拦截
                    await LoadUdtCoreAsync(prevSelection!);
                }
            }
        }
        finally { IsBusy = false; }
    }

    /// <summary>解析 tia_list_udts 文本输出，填充 Udts 列表（每行一个名称，去除前缀符号）。</summary>
    private void ParseUdtNames(string text)
    {
        var keep = SelectedUdt;
        Udts.Clear();
        foreach (var raw in (text ?? "").Replace("\r\n", "\n").Split('\n'))
        {
            var name = raw.Trim().TrimStart('-', ' ', '•', '\t');
            if (string.IsNullOrWhiteSpace(name)) continue;
            // 跳过标题/提示行
            if (name.StartsWith("用户数据类型") || name.Contains("没有任何") || name.Contains("未找到")) continue;
            if (!Udts.Contains(name)) Udts.Add(name);
        }
        // 保持原选中项（若仍存在）
        if (keep != null && Udts.Contains(keep))
            Set(ref _selectedUdt, keep, nameof(SelectedUdt));
        else
            Set(ref _selectedUdt, null, nameof(SelectedUdt));
    }

    /// <summary>选中某个 UDT → 读取其成员并载入上方编辑区，进入编辑模式。</summary>
    private async Task LoadUdtAsync(string udtName)
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            await LoadUdtCoreAsync(udtName);
        }
        finally { IsBusy = false; }
    }

    /// <summary>实际读取并载入 UDT 成员，不含 IsBusy 保护，供已持有 IsBusy 的操作（列表刷新）内部调用。</summary>
    private async Task LoadUdtCoreAsync(string udtName)
    {
        // 同步选中状态（供删除按钮 CanExecute 判断）
        Set(ref _selectedUdt, udtName, nameof(SelectedUdt));
        DeleteSelectedCmd.RaiseCanExecuteChanged();
        var (text, err) = await _main.RunAsync("tia_get_udt",
            new() { ["name"] = udtName }, "读取 UDT " + udtName);
        if (err)
        {
            _main.Notify.Warning($"读取 UDT「{udtName}」失败：{text}");
            return;
        }
        ApplyLoadedUdt(text);
        IsEditMode = true;
    }

    /// <summary>解析 tia_get_udt 结构化输出（@NAME/@VERSION/@MEMBER），填充名称/版本/成员表格。</summary>
    private void ApplyLoadedUdt(string text)
    {
        var loaded = new List<UdtMember>();
        string? name = null, version = null;
        foreach (var line in (text ?? "").Replace("\r\n", "\n").Split('\n'))
        {
            if (line.StartsWith("@NAME\t"))
                name = line.Substring("@NAME\t".Length).Trim();
            else if (line.StartsWith("@VERSION\t"))
                version = line.Substring("@VERSION\t".Length).Trim();
            else if (line.StartsWith("@MEMBER\t"))
            {
                var parts = line.Substring("@MEMBER\t".Length).Split('\t');
                loaded.Add(new UdtMember
                {
                    Name = Field(parts, 0),
                    DataType = string.IsNullOrWhiteSpace(Field(parts, 1)) ? "Bool" : Field(parts, 1),
                    ArraySize = Field(parts, 2),
                    InitialValue = Field(parts, 3),
                    Comment = Field(parts, 4),
                });
            }
        }

        // 替换成员表格（先解除旧订阅，再清空、重新订阅 PropertyChanged → 刷新 SCL）
        foreach (var old in Members) old.PropertyChanged -= OnMemberPropertyChanged;
        Members.Clear();
        foreach (var m in loaded)
        {
            m.PropertyChanged += OnMemberPropertyChanged;
            Members.Add(m);
        }

        if (!string.IsNullOrWhiteSpace(name)) Name = name!;
        if (!string.IsNullOrWhiteSpace(version)) Version = version!;
        SelectedMember = null;
        CreateCmd.RaiseCanExecuteChanged();
        RebuildScl();

        static string Field(string[] arr, int i) => i < arr.Length ? arr[i].Trim() : "";
    }

    /// <summary>新建：清空编辑区、退出编辑模式，恢复到创建新 UDT 状态。</summary>
    private void NewUdt()
    {
        Set(ref _selectedUdt, null, nameof(SelectedUdt));
        DeleteSelectedCmd.RaiseCanExecuteChanged();
        Members.Clear();
        Name = "";
        Version = "0.1";
        IsEditMode = false;
        SelectedMember = null;
        CreateCmd.RaiseCanExecuteChanged();
        RebuildScl();
        _main.Notify.Info("已清空，填写名称和成员后点「创建 UDT」。", "新建 UDT");
    }

    /// <summary>删除列表中当前选中的 UDT。</summary>
    private async Task DeleteSelectedAsync()
    {
        var target = SelectedUdt;
        if (string.IsNullOrWhiteSpace(target)) return;
        IsBusy = true;
        try
        {
            var (text, err) = await _main.RunAsync("tia_delete_udt",
                new() { ["name"] = target! }, "删除 UDT " + target);
            Results = text;
            if (!err)
            {
                _main.Notify.Success($"UDT「{target}」已删除");
                Udts.Remove(target!);
                AvailableTypes.Remove(target!);
                if (IsEditMode && string.Equals(Name, target, StringComparison.Ordinal)) NewUdt();
            }
        }
        finally { IsBusy = false; }
    }

    private async Task DeleteAsync()
    {
        if (string.IsNullOrWhiteSpace(DeleteName)) return;
        IsBusy = true;
        try
        {
            var (text, err) = await _main.RunAsync("tia_delete_udt",
                new() { ["name"] = DeleteName }, "删除 UDT " + DeleteName);
            Results = text;
            if (!err) _main.Notify.Success($"UDT「{DeleteName}」已删除");
        }
        finally { IsBusy = false; }
    }
}
