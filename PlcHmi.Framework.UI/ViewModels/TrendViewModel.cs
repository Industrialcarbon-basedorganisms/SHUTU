using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using Prism.Commands;
using Prism.Mvvm;
using PlcHmi.Framework.Runtime;

namespace PlcHmi.Framework.UI.ViewModels;

/// <summary>
/// 历史趋势/曲线 ViewModel —— 框架级可复用组件。
///
/// 设计理念：
///   不修改 VariableStore/LiveVariable 底层——而是在 UI 层按需订阅选中变量的 PropertyChanged，
///   用环形缓冲区存最近 N 个采样点。切到 Canvas 绘制 Polyline 曲线。
///
/// 内存策略：
///   仅记录当前选中变量（最多 2 条叠加对比），环形缓冲区默认 600 点（10分钟@1秒）。
///   不做"全变量持续录制"——那是专业 historian 的职责，超出框架范围。
///
/// 数据流：
///   VariableStore.ForEach → 填充变量列表 → 用户选择 → 订阅 PropertyChanged
///   → 值变化时采样入 ring buffer → 1秒定时器刷新 → Polyline Points 绑定
/// </summary>
public sealed class TrendViewModel : BindableBase, IDisposable
{
    private readonly System.Timers.Timer _chartTimer;
    private bool _disposed;

    // 环形缓冲区：(timestamp, value) 对
    private readonly double[] _valueBuffer;
    private readonly DateTime[] _timeBuffer;
    private int _bufferHead;
    private int _bufferCount;
    private const int BufferCapacity = 600;

    // 当前订阅的变量
    private LiveVariable? _subscribedVar;

    /// <summary>变量源提供委托：宿主注入，返回可选的数值型变量列表。</summary>
    public Func<IReadOnlyList<TrendVariableItem>>? VariableSourceProvider { get; set; }

    // ===== 变量列表 =====
    public ObservableCollection<TrendVariableItem> AvailableVariables { get; } = new();

    // ===== 选中的变量 =====
    private TrendVariableItem? _selectedVariable;
    public TrendVariableItem? SelectedVariable
    {
        get => _selectedVariable;
        set
        {
            if (SetProperty(ref _selectedVariable, value))
                OnVariableChanged(value);
        }
    }

    // ===== 曲线数据 =====
    public ObservableCollection<Point> ChartPoints { get; } = new();

    private double _minValue;
    public double MinValue { get => _minValue; private set => SetProperty(ref _minValue, value); }

    private double _maxValue;
    public double MaxValue { get => _maxValue; private set => SetProperty(ref _maxValue, value); }

    private string _currentValueText = "—";
    public string CurrentValueText { get => _currentValueText; private set => SetProperty(ref _currentValueText, value); }

    private string _timeRangeText = "—";
    public string TimeRangeText { get => _timeRangeText; private set => SetProperty(ref _timeRangeText, value); }

    private int _sampleCount;
    public int SampleCount { get => _sampleCount; private set => SetProperty(ref _sampleCount, value); }

    // ===== 命令 =====
    public DelegateCommand RefreshVariablesCommand { get; }
    public DelegateCommand ClearCommand { get; }

    public TrendViewModel()
    {
        _valueBuffer = new double[BufferCapacity];
        _timeBuffer = new DateTime[BufferCapacity];
        _chartTimer = new System.Timers.Timer(1000) { AutoReset = true };
        _chartTimer.Elapsed += (_, _) => Application.Current?.Dispatcher.BeginInvoke(RefreshChart);
        _chartTimer.Start();

        RefreshVariablesCommand = new DelegateCommand(RefreshVariableList);
        ClearCommand = new DelegateCommand(ClearBuffer);
    }

    /// <summary>刷新可选变量列表（从 VariableSourceProvider 获取）。</summary>
    public void RefreshVariableList()
    {
        var items = VariableSourceProvider?.Invoke();
        AvailableVariables.Clear();
        if (items is null) return;
        foreach (var item in items)
            AvailableVariables.Add(item);
    }

    /// <summary>变量选择变化：取消旧订阅，订阅新变量。</summary>
    private void OnVariableChanged(TrendVariableItem? item)
    {
        // 取消旧订阅
        if (_subscribedVar is not null)
            _subscribedVar.PropertyChanged -= OnVariablePropertyChanged;
        _subscribedVar = null;

        ClearBuffer();

        if (item is null) return;

        // 查找变量对象
        _subscribedVar = item.VariableRef;
        if (_subscribedVar is not null)
        {
            _subscribedVar.PropertyChanged += OnVariablePropertyChanged;
            // 立即采一个初始值
            RecordSample(_subscribedVar.NumericValue);
        }
    }

    /// <summary>变量属性变化回调（PLC 轮询线程触发）：仅关心 NumericValue 变化。</summary>
    private void OnVariablePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(LiveVariable.NumericValue)) return;
        if (_subscribedVar is null) return;
        // 直接记录（环形缓冲区写入是轻量操作，不需要 Dispatcher）
        RecordSample(_subscribedVar.NumericValue);
    }

    /// <summary>向环形缓冲区写入一个采样点（线程安全：单写者模式，PLC 线程唯一写入）。</summary>
    private void RecordSample(double value)
    {
        var idx = _bufferHead;
        _valueBuffer[idx] = value;
        _timeBuffer[idx] = DateTime.UtcNow;
        _bufferHead = (_bufferHead + 1) % BufferCapacity;
        if (_bufferCount < BufferCapacity) _bufferCount++;
    }

    /// <summary>清空缓冲区。</summary>
    private void ClearBuffer()
    {
        _bufferHead = 0;
        _bufferCount = 0;
        ChartPoints.Clear();
        SampleCount = 0;
    }

    /// <summary>刷新图表（UI 线程，1 秒定时器）：从环形缓冲区读取数据，重建 Polyline Points。</summary>
    private void RefreshChart()
    {
        if (_disposed) return;
        if (_bufferCount == 0) return;

        // 计算最大最小值（用于 Y 轴缩放）
        var min = double.MaxValue;
        var max = double.MinValue;
        for (int i = 0; i < _bufferCount; i++)
        {
            var idx = (_bufferHead - _bufferCount + i + BufferCapacity) % BufferCapacity;
            var v = _valueBuffer[idx];
            if (v < min) min = v;
            if (v > max) max = v;
        }

        // 避免平线（min==max 时给予 10% 余量）
        if (Math.Abs(max - min) < 0.0001)
        {
            var pad = Math.Max(Math.Abs(max) * 0.1, 1.0);
            min -= pad;
            max += pad;
        }

        MinValue = Math.Round(min, 3);
        MaxValue = Math.Round(max, 3);
        SampleCount = _bufferCount;

        // 当前值
        var lastIdx = (_bufferHead - 1 + BufferCapacity) % BufferCapacity;
        CurrentValueText = _valueBuffer[lastIdx].ToString("0.###");

        // 时间范围
        var firstIdx = (_bufferHead - _bufferCount + BufferCapacity) % BufferCapacity;
        var firstTime = _timeBuffer[firstIdx].ToLocalTime();
        var lastTime = _timeBuffer[lastIdx].ToLocalTime();
        TimeRangeText = $"{firstTime:HH:mm:ss} — {lastTime:HH:mm:ss}";

        // 重建 Polyline Points（Canvas 宽度 600，高度 200 为虚拟坐标，View 缩放）
        const double chartWidth = 600.0;
        const double chartHeight = 200.0;
        var range = max - min;

        ChartPoints.Clear();
        for (int i = 0; i < _bufferCount; i++)
        {
            var idx = (_bufferHead - _bufferCount + i + BufferCapacity) % BufferCapacity;
            var x = _bufferCount > 1 ? (double)i / (_bufferCount - 1) * chartWidth : 0;
            var y = chartHeight - (_valueBuffer[idx] - min) / range * chartHeight;
            ChartPoints.Add(new Point(x, y));
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _chartTimer.Stop();
        _chartTimer.Dispose();
        if (_subscribedVar is not null)
            _subscribedVar.PropertyChanged -= OnVariablePropertyChanged;
    }
}

/// <summary>
/// 趋势页可选变量项。
/// </summary>
public sealed class TrendVariableItem
{
    public string Key { get; }
    public string DisplayName { get; }
    public string DeviceName { get; }

    /// <summary>变量对象引用（可能为 null，宿主填充）。</summary>
    internal LiveVariable? VariableRef { get; }

    public TrendVariableItem(string key, string displayName, string deviceName, LiveVariable? variableRef = null)
    {
        Key = key;
        DisplayName = displayName;
        DeviceName = deviceName;
        VariableRef = variableRef;
    }
}
