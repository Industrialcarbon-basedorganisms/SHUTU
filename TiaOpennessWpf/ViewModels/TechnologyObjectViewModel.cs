using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;

namespace TiaOpennessWpf.ViewModels;

/// <summary>
/// 工艺对象 / Motion Control 页面视图模型：列出当前 PLC 软件下的工艺对象（轴等），
/// 创建工艺对象（支持批量），或为已有工艺对象设置参数。
/// 对应 MCP 工具 tia_list_technology_objects / tia_create_technology_object / tia_set_technology_parameter。
/// 人机工效：类型可下拉预选并显示中文说明；未连项目/未选 PLC 时禁用操作并给出原因；
///          批量创建带序号与重名跳过。
/// </summary>
public sealed class TechnologyObjectViewModel : ViewModelBase, Prism.Regions.INavigationAware
{
    private readonly MainViewModel _main;
    private string _typeId = "TO_SpeedAxis";
    private string _name = string.Empty;
    private string _version = string.Empty;
    private int _count = 1;
    private string _paramName = string.Empty;
    private string _paramValue = string.Empty;
    private string _results = "点「列出工艺对象」查看当前 PLC 软件下的轴/工艺对象。";
    private bool _isBusy;
    private readonly ObservableCollection<string> _items = new();
    private string _templateText = string.Empty;

    /// <summary>常见工艺对象类型及中文说明（S7-1500 Motion Control）。</summary>
    private static readonly Dictionary<string, string> TypeCatalog = new()
    {
        ["TO_SpeedAxis"] = "速度轴（仅速度控制，无位置）",
        ["TO_PositioningAxis"] = "定位轴（位置控制，最常用）",
        ["TO_SynchronousAxis"] = "同步轴（可跟随主轴做齿轮/凸轮同步）",
        ["TO_ExternalEncoder"] = "外部编码器（测量外部位置）",
        ["TO_MeasuringInput"] = "测量输入（探针，边沿锁存位置）",
        ["TO_OutputCam"] = "输出凸轮（按位置触发输出）",
        ["TO_CamTrack"] = "凸轮轨迹（多段输出凸轮序列）",
        ["TO_Cam"] = "凸轮曲线（电子凸轮曲线表）",
        ["TO_Kinematics"] = "运动学（多轴机械手/坐标系）",
        ["TO_LeadingAxisProxy"] = "引导轴代理（跨 PLC 主轴代理）",
        ["TO_CommandTable"] = "命令表（预定义运动序列）",
    };

    public TechnologyObjectViewModel() : this(App.MainVm) { }

    public TechnologyObjectViewModel(MainViewModel main)
    {
        _main = main;
        TechnologyTypes = new ObservableCollection<string>(TypeCatalog.Keys);

        ListCmd = new RelayCommand(() => ListAsync(),
            () => !IsBusy && _main.IsMcpRunning && !string.IsNullOrEmpty(_main.SelectedPlc));
        CreateCmd = new RelayCommand(() => CreateAsync(),
            () => !IsBusy && string.IsNullOrEmpty(CreateHint));
        SetParamCmd = new RelayCommand(() => SetParamAsync(),
            () => !IsBusy && _main.IsMcpRunning && !string.IsNullOrEmpty(_main.SelectedPlc)
                           && !string.IsNullOrWhiteSpace(Name) && !string.IsNullOrWhiteSpace(ParamName));
        ExampleCmd = new RelayCommand(FillExampleTemplate, () => !IsBusy);

        // 项目/PLC 状态变化时刷新闸门与提示（命名方法以便 Dispose 时退订）
        _main.PropertyChanged += OnMainPropertyChanged;
    }

    private void OnMainPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.SelectedPlc) or nameof(MainViewModel.IsMcpRunning))
        {
            OnPropertyChanged(nameof(CreateHint));
            OnPropertyChanged(nameof(IsReady));
            ListCmd.RaiseCanExecuteChanged();
            CreateCmd.RaiseCanExecuteChanged();
            SetParamCmd.RaiseCanExecuteChanged();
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

    public ObservableCollection<string> TechnologyTypes { get; }

    public string TypeId
    {
        get => _typeId;
        set
        {
            if (Set(ref _typeId, value))
            {
                OnPropertyChanged(nameof(TypeDescription));
                OnPropertyChanged(nameof(CreateHint));
                CreateCmd.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>当前所选类型的中文说明（未识别则提示可手填）。</summary>
    public string TypeDescription =>
        TypeCatalog.TryGetValue(_typeId?.Trim() ?? "", out var d)
            ? d
            : "自定义类型（请确保 TIA 支持该 TypeIdentifier）";

    public string Name
    {
        get => _name;
        set
        {
            if (Set(ref _name, value))
            {
                OnPropertyChanged(nameof(CreateHint));
                OnPropertyChanged(nameof(CreatePreview));
                CreateCmd.RaiseCanExecuteChanged();
                SetParamCmd.RaiseCanExecuteChanged();
            }
        }
    }

    public string Version { get => _version; set => Set(ref _version, value); }

    /// <summary>创建时批量应用的参数模板（每行 '属性名=值'，# 开头注释）。</summary>
    public string TemplateText
    {
        get => _templateText;
        set => Set(ref _templateText, value);
    }

    /// <summary>创建数量：1=单建，&gt;1=批量（名称作前缀，追加序号 1..N）。</summary>
    public int Count
    {
        get => _count;
        set
        {
            if (Set(ref _count, value))
            {
                OnPropertyChanged(nameof(CreateHint));
                OnPropertyChanged(nameof(CreatePreview));
                CreateCmd.RaiseCanExecuteChanged();
            }
        }
    }

    public string ParamName
    {
        get => _paramName;
        set { if (Set(ref _paramName, value)) SetParamCmd.RaiseCanExecuteChanged(); }
    }

    public string ParamValue { get => _paramValue; set => Set(ref _paramValue, value); }

    public ObservableCollection<string> Items => _items;

    public string Results
    {
        get => _results;
        set => Set(ref _results, value);
    }

    /// <summary>是否具备操作前置条件（MCP 已启动且已选 PLC）。</summary>
    public bool IsReady => _main.IsMcpRunning && !string.IsNullOrEmpty(_main.SelectedPlc);

    /// <summary>创建按钮被禁用时的原因提示（人机工效：让用户知道为什么不能点）。</summary>
    public string CreateHint
    {
        get
        {
            if (!_main.IsMcpRunning)
                return "MCP 未启动：请先在右下角状态栏启动 MCP 并连接 TIA Portal。";
            if (string.IsNullOrEmpty(_main.SelectedPlc))
                return "未选中 PLC：请先在「连接 / 项目」页打开项目并选中 PLC。";
            if (string.IsNullOrWhiteSpace(TypeId))
                return "请选择或填写工艺对象类型。";
            if (string.IsNullOrWhiteSpace(Name))
                return Count > 1 ? "请填写名称前缀。" : "请填写工艺对象名称。";
            if (Count <= 0)
                return "创建数量必须大于 0。";
            return "";
        }
    }

    /// <summary>创建预览（批量时列出将生成的名称）。</summary>
    public string CreatePreview
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Name) || Count <= 0) return "";
            if (Count == 1) return $"将创建：{Name.Trim()}（{TypeId}）";
            var names = new List<string>();
            int shown = Math.Min(Count, 6);
            for (int i = 1; i <= shown; i++) names.Add(Name.Trim() + i);
            var text = $"将批量创建 {Count} 个（{TypeId}）：{string.Join("、", names)}";
            if (Count > shown) text += $" … 其余 {Count - shown} 个";
            return text;
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (!Set(ref _isBusy, value)) return;
            ListCmd.RaiseCanExecuteChanged();
            CreateCmd.RaiseCanExecuteChanged();
            SetParamCmd.RaiseCanExecuteChanged();
        }
    }

    public RelayCommand ListCmd { get; }
    public RelayCommand CreateCmd { get; }
    public RelayCommand SetParamCmd { get; }
    public RelayCommand ExampleCmd { get; }

    private async Task ListAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            var (text, _) = await _main.RunAsync("tia_list_technology_objects", new(), "列出工艺对象");
            Results = text;
            ParseItems(text);
        }
        finally { IsBusy = false; }
    }

    private void ParseItems(string text)
    {
        _items.Clear();
        foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
        {
            var t = line.Trim();
            if (t.StartsWith("- "))
                _items.Add(t.Substring(2));
        }
    }

    private async Task CreateAsync()
    {
        if (IsBusy) return;
        if (!string.IsNullOrEmpty(CreateHint))
        {
            _main.Notify.Warning(CreateHint, "无法创建");
            return;
        }
        IsBusy = true;
        try
        {
            if (Count <= 1)
            {
                var (text, isErr) = await CreateOneAsync(Name.Trim());
                Results = text;
                if (!isErr) _main.Notify.Success("已创建工艺对象：" + Name.Trim());
                else _main.Notify.Warning("创建失败：" + FirstLine(text));
                return;
            }

            // 批量：拉现有名做重名跳过
            var existing = await LoadExistingNamesAsync();
            int ok = 0, skip = 0, fail = 0;
            var log = new System.Text.StringBuilder();
            log.AppendLine($"开始批量创建 {Count} 个工艺对象（{TypeId}）…");
            for (int i = 1; i <= Count; i++)
            {
                var devName = Name.Trim() + i;
                if (existing.Contains(devName))
                {
                    log.AppendLine($"  ⏭ [{i}/{Count}] 已存在，跳过：{devName}");
                    skip++;
                    Results = log.ToString();
                    continue;
                }
                var (text, isErr) = await CreateOneAsync(devName);
                if (isErr) { fail++; log.AppendLine($"  ✗ [{i}/{Count}] {devName}：{FirstLine(text)}"); }
                else { ok++; log.AppendLine($"  ✓ [{i}/{Count}] {devName}"); }
                Results = log.ToString();
            }
            var summary = $"批量创建完成：成功 {ok}，跳过 {skip}，失败 {fail}（共 {Count}）";
            log.AppendLine();
            log.AppendLine(summary);
            Results = log.ToString();
            if (ok > 0) _main.Notify.Success(summary);
            else _main.Notify.Warning(summary);
        }
        finally { IsBusy = false; }
    }

    private void FillExampleTemplate()
    {
        TemplateText = "# 每行一个参数：属性名=值（# 开头为注释，创建时逐个 SetAttribute 应用）\n" +
                       "MaxVelocity=1000.0\n" +
                       "EnableAxisInFeed=true\n";
    }

    private async Task<(string text, bool isError)> CreateOneAsync(string name)
    {
        var args = new Dictionary<string, object?>
        {
            ["typeId"] = TypeId.Trim(),
            ["name"] = name
        };
        if (!string.IsNullOrWhiteSpace(Version))
            args["version"] = Version.Trim();
        if (!string.IsNullOrWhiteSpace(TemplateText))
            args["parameters"] = TemplateText;
        return await _main.RunAsync("tia_create_technology_object", args, "创建工艺对象 " + name);
    }

    /// <summary>拉取现有工艺对象名，用于批量重名预检（失败返回空集，不阻断）。</summary>
    private async Task<HashSet<string>> LoadExistingNamesAsync()
    {
        var set = new HashSet<string>();
        try
        {
            var (text, err) = await _main.RunAsync("tia_list_technology_objects", new(), "列出工艺对象（重名预检）");
            if (err || string.IsNullOrWhiteSpace(text)) return set;
            foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
            {
                var t = line.Trim();
                if (!t.StartsWith("- ")) continue;
                t = t.Substring(2).Trim();
                var sp = t.IndexOf(' ');
                if (sp > 0) t = t[..sp].Trim();
                if (!string.IsNullOrWhiteSpace(t)) set.Add(t);
            }
        }
        catch { /* 预检失败不阻断 */ }
        return set;
    }

    private async Task SetParamAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            var args = new Dictionary<string, object?>
            {
                ["name"] = Name.Trim(),
                ["param"] = ParamName.Trim(),
                ["value"] = ParamValue
            };
            var (text, isErr) = await _main.RunAsync("tia_set_technology_parameter",
                args, "设置工艺对象参数 " + ParamName.Trim());
            Results = text;
            if (!isErr) _main.Notify.Success("已设置参数：" + ParamName.Trim());
            else _main.Notify.Warning("设置参数失败：" + FirstLine(text));
        }
        finally { IsBusy = false; }
    }

    private static string FirstLine(string s) =>
        s.Replace("\r\n", "\n").Split('\n').FirstOrDefault()?.Trim() ?? s;
}
