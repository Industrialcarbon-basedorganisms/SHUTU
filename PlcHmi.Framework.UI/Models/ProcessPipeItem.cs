using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text;

namespace PlcHmi.Framework.UI.Models;

/// <summary>
/// 管道物料类型。决定连线的颜色。
/// </summary>
public enum PipeMaterial
{
    /// <summary>固体（离心机分离出的固体物料）。绿色。</summary>
    Solid,

    /// <summary>液体（液源、混合料、回流等）。蓝色。</summary>
    Liquid,

    /// <summary>气体（排气/加压管道）。灰色。</summary>
    Gas,
}

/// <summary>
/// 管道折线拐点（waypoint）。每个拐点是一个可独立拖拽的中间节点。
/// </summary>
public sealed class PipeWaypoint : INotifyPropertyChanged
{
    private double _x;
    public double X { get => _x; set { _x = value; OnPropertyChanged(); } }

    private double _y;
    public double Y { get => _y; set { _y = value; OnPropertyChanged(); } }

    public PipeWaypoint(double x, double y) { _x = x; _y = y; }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// 工艺流程图管道连线项。表示两台设备间的物料流向。
/// 端点坐标可通过 INPC 变化，以支持编辑模式下跟随设备拖拽。
/// 支持折线（通过 Waypoints 中间拐点）。
/// </summary>
public sealed class ProcessPipeItem : INotifyPropertyChanged
{
    /// <summary>管道起点所属设备键（null=外部固定点，如发酵液入口/回流出口）。</summary>
    public string? FromKey { get; }

    /// <summary>管道终点所属设备键（null=外部固定点）。</summary>
    public string? ToKey { get; }

    /// <summary>物料标签（"固" "液" "回流" "加压" 等）。仅用于持久化/调试，不显示在画布上。</summary>
    public string Label { get; }

    /// <summary>物料类型（决定线条颜色）。</summary>
    public PipeMaterial Material { get; }

    private double _startX;
    /// <summary>起点 X（像素坐标，基于 1100×820 画布）。</summary>
    public double StartX
    {
        get => _startX;
        set { _startX = value; OnPropertyChanged(); RefreshComputed(); }
    }

    private double _startY;
    /// <summary>起点 Y。</summary>
    public double StartY
    {
        get => _startY;
        set { _startY = value; OnPropertyChanged(); RefreshComputed(); }
    }

    private double _endX;
    /// <summary>终点 X。</summary>
    public double EndX
    {
        get => _endX;
        set { _endX = value; OnPropertyChanged(); RefreshComputed(); }
    }

    private double _endY;
    /// <summary>终点 Y。</summary>
    public double EndY
    {
        get => _endY;
        set { _endY = value; OnPropertyChanged(); RefreshComputed(); }
    }

    private bool _isDashed;
    /// <summary>是否虚线。true=虚线，false=实线。默认按 Material 推断。</summary>
    public bool IsDashed
    {
        get => _isDashed;
        set { _isDashed = value; OnPropertyChanged(); }
    }

    private bool _isFlowing;
    /// <summary>
    /// 是否正在流动（由 PLC 变量驱动）。
    /// 当 FlowChecker 返回 true（源设备运行中）且 IsDashed=true 时，流动动画启动。
    /// </summary>
    public bool IsFlowing
    {
        get => _isFlowing;
        set { _isFlowing = value; OnPropertyChanged(); }
    }

    private bool _showArrow;
    /// <summary>是否在管道终点显示方向箭头。默认 false。</summary>
    public bool ShowArrow
    {
        get => _showArrow;
        set { _showArrow = value; OnPropertyChanged(); }
    }

    private bool _showArrowAtStart;
    /// <summary>是否在管道起点显示方向箭头。默认 false。</summary>
    public bool ShowArrowAtStart
    {
        get => _showArrowAtStart;
        set { _showArrowAtStart = value; OnPropertyChanged(); }
    }

    /// <summary>
    /// 折线拐点列表。空 = 直线管道；有拐点 = Start → WP1 → WP2 → ... → End。
    /// </summary>
    public ObservableCollection<PipeWaypoint> Waypoints { get; } = new();

    /// <summary>
    /// Polyline.Points 绑定用："x1,y1 x2,y2 ..." 格式字符串。
    /// WPF 内置 TypeConverter 自动解析为 PointCollection。
    /// </summary>
    public string PointsString
    {
        get
        {
            var sb = new StringBuilder();
            sb.Append(_startX).Append(',').Append(_startY);
            foreach (var wp in Waypoints)
                sb.Append(' ').Append(wp.X).Append(',').Append(wp.Y);
            sb.Append(' ').Append(_endX).Append(',').Append(_endY);
            return sb.ToString();
        }
    }

    /// <summary>箭头起点 X（折线时取最后一段起点，用于终点箭头方向计算）。</summary>
    public double ArrowFromX => Waypoints.Count > 0 ? Waypoints[^1].X : _startX;
    /// <summary>箭头起点 Y。</summary>
    public double ArrowFromY => Waypoints.Count > 0 ? Waypoints[^1].Y : _startY;

    /// <summary>起点箭头参考 X（折线时取第一段终点，用于起点箭头方向计算）。</summary>
    public double ArrowToX => Waypoints.Count > 0 ? Waypoints[0].X : _endX;
    /// <summary>起点箭头参考 Y。</summary>
    public double ArrowToY => Waypoints.Count > 0 ? Waypoints[0].Y : _endY;

    /// <summary>
    /// 流动状态检查回调。由宿主设置，返回源设备是否运行中。
    /// 管道不自己订阅 PLC 变量，而是通过此回调由 ViewModel 驱动。
    /// </summary>
    public Func<bool>? FlowChecker { get; set; }

    /// <summary>
    /// 由 ViewModel 调用：检查 FlowChecker 并更新 IsFlowing。
    /// </summary>
    public void RefreshFlowing()
    {
        IsFlowing = FlowChecker?.Invoke() ?? false;
    }

    public ProcessPipeItem(string? fromKey, double startX, double startY,
        string? toKey, double endX, double endY,
        string label, PipeMaterial material)
    {
        FromKey = fromKey;
        _startX = startX;
        _startY = startY;
        ToKey = toKey;
        _endX = endX;
        _endY = endY;
        Label = label;
        Material = material;
        // 默认：液体和气体为虚线，固体为实线
        _isDashed = material is PipeMaterial.Liquid or PipeMaterial.Gas;
        // 拐点变化 → 刷新 Polyline 点串和箭头方向
        Waypoints.CollectionChanged += OnWaypointsCollectionChanged;
    }

    private void OnWaypointsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is not null)
            foreach (PipeWaypoint wp in e.OldItems)
                wp.PropertyChanged -= OnWaypointMoved;
        if (e.NewItems is not null)
            foreach (PipeWaypoint wp in e.NewItems)
                wp.PropertyChanged += OnWaypointMoved;
        RefreshComputed();
    }

    private void OnWaypointMoved(object? sender, PropertyChangedEventArgs e) => RefreshComputed();

    /// <summary>刷新 Polyline 点串和箭头方向计算属性。</summary>
    private void RefreshComputed()
    {
        OnPropertyChanged(nameof(PointsString));
        OnPropertyChanged(nameof(ArrowFromX));
        OnPropertyChanged(nameof(ArrowFromY));
        OnPropertyChanged(nameof(ArrowToX));
        OnPropertyChanged(nameof(ArrowToY));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
