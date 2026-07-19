using System.ComponentModel;
using System.Runtime.CompilerServices;
using PlcHmi.Framework.Runtime;

namespace PlcHmi.Framework.UI.Models;

/// <summary>
/// 工艺流程图设备节点项。每个设备在 Canvas 上对应一个圆角方块。
/// 包含设备元数据（坐标/类型/名称）和实时数据引用（状态/重量/温度）。
/// 实现 INPC 供状态映射属性驱动 UI 颜色变化。
/// CanvasX/CanvasY 也支持 INPC，编辑模式下可拖拽修改。
/// </summary>
public sealed class ProcessNodeItem : INotifyPropertyChanged, IDisposable
{
    /// <summary>设备键（如 "TankA" "CentrifugeA"），与 VariableStore 的 DeviceKey 一致。</summary>
    public string DeviceKey { get; }

    /// <summary>显示名（如 "液源罐A" "离心机A"）。</summary>
    private string _displayName;
    public string DisplayName
    {
        get => _displayName;
        set { _displayName = value; OnPropertyChanged(); }
    }

    /// <summary>
    /// 节点类型（决定图标文字和管道连接位置）：
    /// Source / Transfer / Receiver / MixTank / Centrifuge / WaterTank。
    /// </summary>
    public string NodeType { get; }

    private double _canvasX;

    /// <summary>Canvas 坐标 X（左上角）。编辑模式下可拖拽修改。</summary>
    public double CanvasX
    {
        get => _canvasX;
        set { _canvasX = value; OnPropertyChanged(); }
    }

    private double _canvasY;

    /// <summary>Canvas 坐标 Y（左上角）。编辑模式下可拖拽修改。</summary>
    public double CanvasY
    {
        get => _canvasY;
        set { _canvasY = value; OnPropertyChanged(); }
    }

    private double _width;

    /// <summary>节点宽度。编辑模式下可拖拽右下角调整。下限 <see cref="MinWidth"/>：普通设备建议最小 120（保证两列单元格可容下），阀门可小至 50。</summary>
    public double Width
    {
        get => _width;
        set { _width = Math.Max(MinWidth, value); OnPropertyChanged(); }
    }

    private double _height;
    /// <summary>节点高度。编辑模式下可拖拽右下角调整。下限 <see cref="MinHeight"/>：普通设备建议最小 70（保证 3 行单元格可容下），阀门可小至 20。</summary>
    public double Height
    {
        get => _height;
        set { _height = Math.Max(MinHeight, value); OnPropertyChanged(); }
    }

    /// <summary>宽度下限（阀门可更小）。</summary>
    public const double MinWidth = 50.0;
    /// <summary>高度下限（阀门可更小）。</summary>
    public const double MinHeight = 20.0;

    /// <summary>
    /// 按节点类型查表得到默认尺寸（宽, 高）。统一宽度 150；高度按设备行数：
    /// 3 行（罐/混合/离心/阀门有反馈）≈108；2 行（阀门无反馈）≈88；1 行（水箱）≈68。
    /// 紧凑布局，适配 10×13 网格跨度的画布分布。
    /// </summary>
    private static readonly Dictionary<string, (double w, double h)> DefaultSizes = new()
    {
        ["Source"] = (150, 108),
        ["Transfer"] = (150, 108),
        ["Receiver"] = (150, 108),
        ["MixTank"] = (150, 108),
        ["Centrifuge"] = (150, 108),
        ["CheckValve"] = (78, 28),
        ["HubValve"] = (78, 28),
        ["WaterTank"] = (150, 68),
        ["TextLabel"] = (100, 36),
        ["Custom"] = (150, 96),
    };

    /// <summary>按节点类型返回默认尺寸；未知类型回退到 Custom 尺寸。</summary>
    public static (double w, double h) GetDefaultSize(string nodeType)
        => DefaultSizes.TryGetValue(nodeType ?? "", out var s) ? s : DefaultSizes["Custom"];

    /// <summary>状态变量引用（可能为 null）。</summary>
    public LiveVariable? StateVar { get; private set; }

    // ===== 阀门信号变量（仅 CheckValve/HubValve 节点使用）=====
    /// <summary>开到位信号。</summary>
    public LiveVariable? ValveOpenSignal { get; set; }
    /// <summary>关到位信号。</summary>
    public LiveVariable? ValveCloseSignal { get; set; }
    /// <summary>屏蔽信号。</summary>
    public LiveVariable? ValveShieldSignal { get; set; }
    /// <summary>阀门输出信号。</summary>
    public LiveVariable? ValveOutputSignal { get; set; }

    /// <summary>是否使用阀门图形渲染（CheckValve / HubValve）。</summary>
    public bool HasValveGlyph => NodeType is "CheckValve" or "HubValve";

    /// <summary>是否纯文本标注卡片（无 PLC 变量，仅显示文字标识位置）。</summary>
    public bool IsTextLabel => NodeType == "TextLabel";

    private bool _isSelected;
    /// <summary>编辑模式下 Ctrl+点击多选状态，驱动蓝色加粗边框视觉反馈。</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set { _isSelected = value; OnPropertyChanged(); }
    }

    // 订阅管理：避免对长生命周期 LiveVariable 的匿名 lambda 订阅泄漏
    private PropertyChangedEventHandler? _stateHandler;

    /// <summary>
    /// 动态显示指标一维列表（温度/重量/压力/pH 等）。
    /// 旧字段，保留用于双击编辑对话框勾选与布局持久化（一维持久化向后兼容）。
    /// 重构后卡片主渲染源改为 <see cref="Rows"/>；本列表由 FillRows 同步填充。
    /// <para>
    /// ⚠ 同步约束：修改本列表后必须调用 <see cref="ProcessNodeBuilder.FillRows"/> /
    /// <see cref="ProcessNodeBuilder.ClearRows"/> 或 <see cref="RebuildRowsFromMetrics"/>
    /// 以保持 Rows 与 Metrics 一致，否则 UI 显示将不同步。
    /// </para>
    /// </summary>
    public List<NodeMetric> Metrics { get; } = new();

    /// <summary>
    /// 卡片显示的行列表（重构后的主渲染源）。每行最多两个单元格（两列布局）。
    /// 由宿主 FillRows 按设备类型构建；双击编辑保存后由 RebuildRowsFromMetrics 重建。
    /// <para>
    /// ⚠ 同步约束：禁止在未同步 Metrics 的情况下单独清空/添加 Rows。
    /// 请统一通过 <see cref="ProcessNodeBuilder"/> 的方法操作。
    /// </para>
    /// </summary>
    public List<NodeRow> Rows { get; } = new();

    private string _categoryColor = "";
    /// <summary>分类色（16进制，如 "#3B82F6"）。驱动节点左侧色条。</summary>
    public string CategoryColor
    {
        get => _categoryColor;
        set { _categoryColor = value; OnPropertyChanged(); }
    }

    private string _statusText = "—";
    private bool _isFault;
    private bool _isRunning;

    /// <summary>状态文字（由状态字节映射，如 "待机" "自动" "故障"）。</summary>
    public string StatusText
    {
        get => _statusText;
        set { _statusText = value; OnPropertyChanged(); }
    }

    /// <summary>是否故障（状态字节=10），驱动红色边框。</summary>
    public bool IsFault
    {
        get => _isFault;
        set
        {
            var wasFault = _isFault;
            _isFault = value;
            OnPropertyChanged();
            // 从非故障→故障时触发事件，供 View 自动滚动定位
            if (!wasFault && value)
                FaultFlared?.Invoke(this);
        }
    }

    /// <summary>当节点状态变为故障时触发一次。</summary>
    public event Action<ProcessNodeItem>? FaultFlared;

    /// <summary>是否运行中（状态字节=4/5/6/8/11+），驱动绿色边框。</summary>
    public bool IsRunning
    {
        get => _isRunning;
        set { _isRunning = value; OnPropertyChanged(); }
    }

    public ProcessNodeItem(string deviceKey, string displayName, string nodeType,
        double canvasX, double canvasY,
        LiveVariable? stateVar = null)
    {
        DeviceKey = deviceKey;
        _displayName = displayName;
        NodeType = nodeType;
        _canvasX = canvasX;
        _canvasY = canvasY;
        // 按设备类型设默认尺寸（统一宽 160 + 类型化高）
        var (w, h) = GetDefaultSize(nodeType);
        _width = w;
        _height = h;
        BindStateVariable(stateVar);
    }

    /// <summary>
    /// 绑定状态变量并订阅其 PropertyChanged。
    /// 先退订旧订阅再订阅新的，防止泄漏。
    /// </summary>
    public void BindStateVariable(LiveVariable? stateVar)
    {
        // 退订旧的
        if (StateVar is not null && _stateHandler is not null)
            StateVar.PropertyChanged -= _stateHandler;

        StateVar = stateVar;
        _stateHandler = null;

        if (stateVar is null) return;

        UpdateStateFromByte((byte)stateVar.NumericValue);
        _stateHandler = (_, _) =>
        {
            try { UpdateStateFromByte((byte)stateVar.NumericValue); }
            catch
            {
                // 单个节点状态更新失败不应中断 PLC 通信线程的事件链
            }
        };
        stateVar.PropertyChanged += _stateHandler;
    }

    // ===== PLC 状态字节常量（UpdateStateFromByte 的映射依据） =====
    private const byte StateInit = 0;
    private const byte StateSelfCheck = 1;
    private const byte StateStandby = 2;
    private const byte StateManual = 3;
    private const byte StateSemiAuto = 4;
    private const byte StateAuto = 5;
    private const byte StateHold = 6;
    private const byte StatePause = 7;
    private const byte StateComplete = 8;
    private const byte StateStop = 9;
    private const byte StateFault = 10;

    /// <summary>
    /// 从状态字节更新 StatusText / IsFault / IsRunning。
    /// 
    /// 线程安全：LiveVariable 的 PropertyChanged 由 PLC 通信后台线程触发，
    /// 本库依赖 WPF 绑定引擎自动将跨线程 INPC 通知 marshal 到 UI 线程
    /// （WPF 对标量属性的跨线程 INPC 有内置支持）。
    /// </summary>
    public void UpdateStateFromByte(byte stateByte)
    {
        // 故障
        IsFault = stateByte == StateFault;
        // 运行中：半自动/自动/保持/完成/自动子状态(11+)
        // 排除：暂停/停止 — 这些不是运行状态
        IsRunning = stateByte is StateSemiAuto or StateAuto or StateHold or StateComplete or >= 11;
        // 状态文字（主状态映射）
        StatusText = stateByte switch
        {
            StateInit       => "初始",
            StateSelfCheck  => "自检",
            StateStandby    => "待机",
            StateManual     => "手动",
            StateSemiAuto   => "半自动",
            StateAuto       => "自动",
            StateHold       => "保持",
            StatePause      => "暂停",
            StateComplete   => "完成",
            StateStop       => "停止",
            StateFault      => "故障",
            _               => stateByte >= 11 ? "自动" : "—",
        };
    }

    public void Dispose()
    {
        if (StateVar is not null && _stateHandler is not null)
            StateVar.PropertyChanged -= _stateHandler;
        // 释放 Rows 中持有文本源订阅的 NodeMetric（StateText 类型单元格）
        foreach (var row in Rows)
            foreach (var cell in row.Cells)
                cell.Dispose();
        // 清除 FaultFlared 事件订阅，防止长生命周期订阅者持有对本节点的强引用导致泄漏
        FaultFlared = null;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    // ===== 按节点类型的分类色（16进制，可统一管理主题色） =====
    // 设计约束：采用低饱和度色板，避免与状态语义色（红/绿/橙）撞车。
    // 红色仅留给「故障」、绿色仅留给「运行/开到位」、橙色仅留给「等待/屏蔽」。
    public static readonly string ColorSource = "#4F6D9E";     // 降饱和蓝
    public static readonly string ColorTransfer = "#6E6199";   // 降饱和紫
    public static readonly string ColorReceiver = "#3D7A75";   // 降饱和青（非纯绿）
    public static readonly string ColorMixTank = "#8C7A55";    // 降饱和金棕（非纯橙）
    public static readonly string ColorCentrifuge = "#9E5F5B"; // 降饱和砖红（非警示红）
    public static readonly string ColorWaterTank = "#4A8A99";  // 降饱和青蓝
    public static readonly string ColorCheckValve = "#5B6BB5"; // 降饱和靛
    public static readonly string ColorHubValve = "#A85E86";   // 降饱和玫
    public static readonly string ColorTextLabel = "#9CA3AF";  // 中性灰（不变）
    public static readonly string ColorCustom = "#6B7280";     // 中性灰（不变）

    /// <summary>
    /// 按节点类型返回分类色（16进制）。
    /// </summary>
    public static string GetColorByType(string nodeType) => nodeType switch
    {
        "Source"     => ColorSource,
        "Transfer"   => ColorTransfer,
        "Receiver"   => ColorReceiver,
        "MixTank"    => ColorMixTank,
        "Centrifuge" => ColorCentrifuge,
        "WaterTank"  => ColorWaterTank,
        "CheckValve" => ColorCheckValve,
        "HubValve"   => ColorHubValve,
        "TextLabel"  => ColorTextLabel,
        "Custom"     => ColorCustom,
        _            => "",
    };

    /// <summary>
    /// 旧版（高饱和）分类色 → 新版（低饱和）的迁移映射。
    /// 加载持久化布局时，若节点存的是旧默认色，自动升级为新默认色。
    /// 用户自定义的颜色（不在映射表中）原样保留。
    /// </summary>
    private static readonly Dictionary<string, string> LegacyColorMigration = new()
    {
        ["#3B82F6"] = ColorSource,     // 旧源罐蓝
        ["#8B5CF6"] = ColorTransfer,   // 旧中转紫
        ["#10B981"] = ColorReceiver,   // 旧接收绿（原撞运行绿）
        ["#F59E0B"] = ColorMixTank,    // 旧混合橙（原撞等待橙）
        ["#EF4444"] = ColorCentrifuge, // 旧离心红（原撞故障红）
        ["#06B6D4"] = ColorWaterTank,  // 旧水箱青
        ["#6366F1"] = ColorCheckValve, // 旧单向阀靛
        ["#EC4899"] = ColorHubValve,   // 旧集中阀玫
    };

    /// <summary>
    /// 迁移持久化布局中的旧分类色到新色板。
    /// 若是旧默认色则替换为新默认色；否则（用户自定义色）原样返回。
    /// 大小写不敏感比较。
    /// </summary>
    public static string MigrateLegacyColor(string? color)
    {
        if (string.IsNullOrEmpty(color))
            return color ?? "";
        if (LegacyColorMigration.TryGetValue(color.ToUpperInvariant(), out var migrated))
            return migrated;
        return color;
    }
}
