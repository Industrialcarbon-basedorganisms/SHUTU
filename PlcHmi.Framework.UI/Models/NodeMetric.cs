using System.ComponentModel;
using System.Runtime.CompilerServices;
using PlcHmi.Framework.Runtime;

namespace PlcHmi.Framework.UI.Models;

/// <summary>
/// 单元格渲染类型：数值 / 运行状态开关量 / 布尔标志 / 状态机文本。
/// XAML 的 CellTpl 模板按 Kind 切换可见的子布局。
/// </summary>
public enum NodeMetricKind
{
    /// <summary>数值型（默认）：Label + 值 + 单位。Var 为 null 时显示 "—"。</summary>
    Value,

    /// <summary>运行状态开关量：小状态灯 + 两态文字（TrueText/FalseText）。如"主机运行"。</summary>
    Status,

    /// <summary>布尔标志：小色块（真=绿/假=灰）+ 文字。如"开到位""屏蔽""输出"。</summary>
    Flag,

    /// <summary>
    /// 纯指示灯 + 标签（无两态文字）。用于离心机的油泵/主机/辅机启停指示：
    /// 绿灯亮=运行，灰灯=停止，只显示设备名不显示运行/停止文字。
    /// </summary>
    Led,

    /// <summary>
    /// 状态机文本：显示由 <see cref="NodeMetric.TextProvider"/> 提供的动态文本（如节点的 StatusText）。
    /// 用于行1的"状态机当前状态"格，其值不来自 PLC 变量而是节点自身的状态映射。
    /// </summary>
    StateText,

    /// <summary>
    /// 紧凑指示灯：6px LED + 2 字标签（无两态文字），4 个信号可放同一行。
    /// 用于阀门的开到位/关到位/屏蔽/输出等布尔信号，最大化节省卡片空间。
    /// LED 颜色：Var.BoolValue=true 时绿色，false 时灰色。
    /// </summary>
    CompactLed,
}

/// <summary>
/// 设备节点的单个显示指标（标签 + 实时值 + 单位）。
/// 旧版仅用于 ProcessNodeItem.Metrics 一维列表；重构后同时作为 NodeRow.Cells 的单元格，
/// 通过 <see cref="Kind"/> 区分数值/开关量/状态文本渲染。
/// 实现 INPC 以支持 <see cref="StateText"/> 类型单元格的动态文本通知。
/// Var 为 null（且无 TextProvider）时 XAML FallbackValue 显示 "—"。
/// </summary>
public sealed class NodeMetric : INotifyPropertyChanged, IDisposable
{
    /// <summary>显示标签（如 "温度" "重量" "压力"）。</summary>
    public string Label { get; }

    /// <summary>单位后缀（如 "°C" "kg" "bar"），空串表示无单位。</summary>
    public string Unit { get; }

    /// <summary>关联的活变量（XAML 绑定 Var.DisplayValue 获取实时值）。可能为 null。</summary>
    public LiveVariable? Var { get; }

    /// <summary>渲染类型，决定 CellTpl 用哪种子布局。默认 Value。</summary>
    public NodeMetricKind Kind { get; init; } = NodeMetricKind.Value;

    /// <summary>
    /// 开关量(Flag/Status)为真时显示的文字（如"运行""开""已屏蔽"）。默认"运行"。
    /// </summary>
    public string TrueText { get; init; } = "运行";

    /// <summary>
    /// 开关量(Flag/Status)为假时显示的文字（如"停止""关""未屏蔽"）。默认"停止"。
    /// </summary>
    public string FalseText { get; init; } = "停止";

    /// <summary>
    /// <see cref="StateText"/> 类型单元格的动态文本提供者（如 () => node.StatusText）。
    /// 仅 Kind=StateText 时使用。设置后单元格会显示该文本而非 Var 值。
    /// </summary>
    public Func<string>? TextProvider { get; set; }

    private string? _dynamicText;

    /// <summary>
    /// StateText 类型单元格的当前文本值（由 TextProvider 拉取，INPC 通知）。
    /// 其他 Kind 不使用本属性。仅当值真正变化时才触发通知。
    /// </summary>
    public string? DynamicText
    {
        get => _dynamicText;
        private set
        {
            if (!string.Equals(_dynamicText, value, StringComparison.Ordinal))
            {
                _dynamicText = value;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>StateText 格无文本源时的占位符。</summary>
    private const string NoDataText = "—";

    /// <summary>
    /// 被监听的源对象（如父节点），其 PropertyChanged 变化时重新拉取 TextProvider 文本。
    /// 仅 StateText 类型使用，Dispose 时退订以防泄漏。
    /// </summary>
    private INotifyPropertyChanged? _textSource;
    private PropertyChangedEventHandler? _sourceHandler;

    public NodeMetric(string label, LiveVariable? var, string unit = "")
    {
        Label = label;
        Var = var;
        Unit = unit;
    }

    /// <summary>
    /// 绑定动态文本源：监听 source 的 PropertyChanged，变化时用 provider 重新拉取文本。
    /// 用于 StateText 类型单元格显示父节点的 StatusText。
    /// </summary>
    /// <param name="source">被监听的对象（如父节点），不能为 null。</param>
    /// <param name="provider">动态文本提供委托，不能为 null。</param>
    public void BindTextSource(INotifyPropertyChanged source, Func<string> provider)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(provider);

        TextProvider = provider;
        _textSource = source;
        RefreshText();
        _sourceHandler = (_, _) => RefreshText();
        source.PropertyChanged += _sourceHandler;
    }

    /// <summary>
    /// 从 TextProvider 拉取最新文本。provider 返回 null/空串或抛异常时显示占位符 "—"。
    /// 
    /// 线程安全：source 的 PropertyChanged 可能从 PLC 通信后台线程触发。
    /// 本库作为通用框架不直接引用 Dispatcher，依赖 WPF 绑定引擎自动将
    /// INotifyPropertyChanged 的跨线程通知 marshal 到 UI 线程（WPF 对标量属性
    /// 的跨线程 INPC 有内置支持）。
    /// </summary>
    private void RefreshText()
    {
        string? text;
        try
        {
            text = TextProvider?.Invoke();
        }
        catch
        {
            // provider 内部可能访问已释放对象等，吞掉异常防止 UI 更新链中断
            text = NoDataText;
        }
        DynamicText = text ?? NoDataText;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public void Dispose()
    {
        if (_textSource is not null && _sourceHandler is not null)
            _textSource.PropertyChanged -= _sourceHandler;
        _textSource = null;
        _sourceHandler = null;
    }
}
