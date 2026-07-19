using System.Buffers;
using System.Runtime.CompilerServices;
using System.ComponentModel;
using PlcHmi.Framework.Hmi;

namespace PlcHmi.Framework.Runtime;

// ============================================================================
//  活变量模型 —— 通用框架核心组件，不含项目专属逻辑。
//  既承载点位配置（名称/偏移/类型/语义），又承载 PLC 实时值，可直接被 WPF 绑定。
//
//  解耦设计：
//   - 设备归属用 string DeviceKey（不依赖项目专属枚举），由调用方传入（如 DeviceId.ToString()）。
//   - 字节序解码委托 IPlcValueCodec（默认 S7 大端），支持多厂商。
//   - 显示文本（开/关）委托 ILocalizer（默认中文），支持多语言。
//   - 语义用通用角色 PointSemantic + 项目专属细分 Tag(string?)，框架不绑死工艺语义。
//
//  数据质量（SCADA/OPC UA 基线）：
//   - Quality 反映值是否可信：WaitingForData（首帧前）/ Good（解码成功）/ Bad（越界/失败）。
//   - TimestampUtc 记录最近一次成功更新时间，供 UI 显示"陈旧度"。
// ============================================================================

/// <summary>
/// 一个"活变量"：既承载点位配置（名称/偏移/类型/语义），又承载 PLC 实时值。
///
/// 设计要点（性能关键）：
///  1) 对象在导入/配置加载时创建一次，之后永不重建——PLC 来帧只更新 <see cref="UpdateValue"/>。
///  2) 仅当值真正变化时才触发 <see cref="INotifyPropertyChanged.PropertyChanged"/>，
///     避免无谓的 UI 刷新（阀门状态不变就不通知）。
///  3) 实现 INPC，可直接被 WPF 数据绑定订阅。
/// </summary>
public sealed class LiveVariable : INotifyPropertyChanged, IDisposable
{
    /// <summary>全局唯一键，格式"设备名.变量名"（如 "TankC.重量"）。用于页面绑定。</summary>
    public string Key { get; }

    /// <summary>变量名（来自博途，如 "重量" "6#阀" "加压"）。</summary>
    public string Name { get; }

    /// <summary>所属设备显示名（如 "R2005C罐子"）。无设备归属的为 Localizer.GlobalDeviceName。</summary>
    public string DeviceName { get; }

    /// <summary>
    /// 所属设备唯一键（由调用方提供，如 DeviceId.ToString()；未知设备的变量为 null）。
    /// 格式约定：任意非空字符串，**大小写不敏感**（VariableStore 用 OrdinalIgnoreCase 比较，
    /// "TankA" 与 "tanka" 视为同一设备）。建议避免空格与特殊字符，推荐用枚举名/PLC 标签名。
    /// </summary>
    public string? DeviceKey { get; }

    /// <summary>DB 块字节偏移。</summary>
    public int ByteOffset { get; }

    /// <summary>
    /// 位地址（0-7），仅 Bool 有意义。
    /// <b>双重含义（节省空间）</b>：字符串型(String/WString)此字段表示字符串区的<b>字节长度</b>（0=从 ByteOffset 到 DB 块末尾按配置区读取）。
    /// 调用方在创建点位时须按类型正确填写：Bool→位地址，String/WString→字符串区字节数，其余类型→0。
    /// </summary>
    public int Bit { get; }

    /// <summary>PLC 读取类型（决定如何从字节流取值）。</summary>
    public VariableType VarType { get; }

    /// <summary>语义角色（通用 HMI 角色，用于按角色查询与 UI 分组）。</summary>
    public PointSemantic Semantic { get; }

    /// <summary>
    /// 项目专属细分标签（如 "Weight"/"Pressure"/"Temperature"）。
    /// 框架只认通用角色 <see cref="Semantic"/>，Tag 由项目层自由填写，用于更细的筛选/显示。
    /// </summary>
    public string? Tag { get; }

    /// <summary>注释（如 "去R2005B阀"），来自博途。可选。</summary>
    public string? Comment { get; }

    /// <summary>所属组（Struct/UDT 名，如 "设备控制" "压力"），来自博途层级。</summary>
    public string? Group { get; }

    /// <summary>本变量值解码所用的编解码器（决定字节序，默认 S7 大端）。</summary>
    public IPlcValueCodec Codec { get; }

    // ---- 运行时值 ----
    private double _numericValue;
    private bool _boolValue;
    private string? _stringValue;
    private VariableQuality _quality = VariableQuality.WaitingForData;
    private DateTime _timestampUtc;

    /// <summary>
    /// 数值变化去抖阈值（可注入，默认吸收 S7 Real 末位抖动）。
    /// 详见 <see cref="NumericDebounceOptions"/>。整型相等比较天然精确，阈值不影响它们。
    /// </summary>
    private readonly NumericDebounceOptions _debounce;

    /// <summary>数值型实时值（Real/Byte/Word/Int 模拟量等）。仅当变化才通知。</summary>
    public double NumericValue
    {
        get => _numericValue;
        private set
        {
            // 组合阈值去抖：相对量级 + 绝对地板（注入的 _debounce，默认 1e-5/1e-6）
            if (Math.Abs(_numericValue - value) >
                Math.Abs(value) * _debounce.RelativeEpsilon + _debounce.AbsoluteEpsilon)
            {
                _numericValue = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(DisplayValue));
            }
        }
    }

    /// <summary>布尔型实时值（Bool：阀门/控制位/报警位）。仅当变化才通知。</summary>
    public bool BoolValue
    {
        get => _boolValue;
        private set
        {
            if (_boolValue != value)
            {
                _boolValue = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(DisplayValue));
            }
        }
    }

    /// <summary>字符串型实时值（String/WString）。仅当变化才通知。</summary>
    public string? StringValue
    {
        get => _stringValue;
        private set
        {
            if (!string.Equals(_stringValue, value, StringComparison.Ordinal))
            {
                _stringValue = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(DisplayValue));
            }
        }
    }

    /// <summary>当前值的数据质量（WaitingForData/Good/Bad）。变化才通知。</summary>
    public VariableQuality Quality
    {
        get => _quality;
        private set
        {
            if (_quality != value)
            {
                _quality = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(DisplayValue));
            }
        }
    }

    /// <summary>最近一次成功更新时间（UTC）。Quality=Good 时刷新。</summary>
    public DateTime TimestampUtc
    {
        get => _timestampUtc;
        private set
        {
            if (_timestampUtc != value)
            {
                _timestampUtc = value;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>
    /// 统一的显示值（页面绑定用）：
    ///  - Quality=Bad 或 WaitingForData → "—"（数据不可信/无数据）；
    ///  - Bool → 开/关（走 Localizer）；
    ///  - String/WString → StringValue；
    ///  - Tag="Time" → 毫秒数值格式化为时长（1d 2h 03m 05s），S7 Time 语义更直观；
    ///  - 其余数值 → 原值（3 位小数）。
    /// </summary>
    public string DisplayValue
    {
        get
        {
            if (_quality is VariableQuality.Bad or VariableQuality.WaitingForData)
                return LiveVariableLocalizer.Current.NoData;
            if (VarType == VariableType.Bool)
                return BoolValue ? LiveVariableLocalizer.Current.BoolOn : LiveVariableLocalizer.Current.BoolOff;
            if (VarType is VariableType.String or VariableType.WString)
                return StringValue ?? string.Empty;
            // S7 Time 语义：项目层把计时器变量标记 Tag="Time"，框架据此把毫秒数值格式化为人类可读时长，
            // 避免用户看到"4830000"这样的大整数而困惑。
            if (Tag == "Time")
                return FormatDuration(NumericValue);
            return NumericValue.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    /// <summary>把毫秒数值格式化为时长（d\.h\:mm\:ss），仅用于 Tag="Time" 的显示。</summary>
    private static string FormatDuration(double milliseconds)
    {
        if (milliseconds < 0) return "-" + FormatDuration(-milliseconds);
        var ts = TimeSpan.FromMilliseconds(milliseconds);
        // 短于 1 天省略天；整 0 显示 "0s"
        return ts.TotalDays >= 1
            ? ts.ToString(@"d\d\ h\h\ mm\m\ ss\s")
            : ts.ToString(@"h\h\ mm\m\ ss\s");
    }

    public LiveVariable(string key, string name, string deviceName,
        int byteOffset, int bit, VariableType varType,
        PointSemantic semantic, string? deviceKey = null,
        string? tag = null, string? comment = null, string? group = null,
        IPlcValueCodec? codec = null, NumericDebounceOptions? debounce = null)
    {
        Key = key;
        Name = name;
        DeviceName = deviceName;
        DeviceKey = deviceKey;
        ByteOffset = byteOffset;
        Bit = bit;
        VarType = varType;
        Semantic = semantic;
        Tag = tag;
        Comment = comment;
        Group = group;
        Codec = codec ?? S7BigEndianCodec.Instance;
        _debounce = debounce ?? NumericDebounceOptions.Default;
        // 订阅全局语言切换：LiveVariableLocalizer.Current 变化时自动刷新 DisplayValue，
        // 让 WPF 绑定在运行时热切换语言后立即更新（无需值本身变化）。
        // 静态事件持有本实例强引用——变量生命周期通常等于进程（配置加载后不销毁），无泄漏；
        // 但若未来支持动态移除变量，须调用 Dispose 取消订阅（见 Dispose），否则静态事件会阻止 GC。
        LiveVariableLocalizer.LanguageChanged += OnLanguageChanged;
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        // 仅 Bool 变量的 DisplayValue 依赖本地化文本（开/关）；其余类型不受影响。
        // 但简单起见统一触发刷新——WPF 绑定会重新读取 DisplayValue，无实际值变化时开销极低。
        if (VarType == VariableType.Bool)
            OnPropertyChanged(nameof(DisplayValue));
    }

    /// <summary>
    /// 从原始字节更新本变量的值（仅变化才触发通知）。
    /// 越界返回不更新且置 Quality=Bad；成功则 Quality=Good + 刷新时间戳。
    /// </summary>
    /// <param name="rawBytes">完整 DB 块字节（byte[] 隐式转换为 ReadOnlySpan，零分配）。</param>
    public void UpdateValue(ReadOnlySpan<byte> rawBytes)
    {
        // Bool：按位读取
        if (VarType == VariableType.Bool)
        {
            if ((uint)ByteOffset >= (uint)rawBytes.Length)
            {
                Quality = VariableQuality.Bad;
                return;
            }
            BoolValue = Codec.ReadBit(rawBytes.Slice(ByteOffset, 1), Bit);
            OnGood();
            return;
        }

        // 字符串型：从 ByteOffset 起读取字符串区（长度由 Bit 字段承载，0=按 codec 内置规则）
        if (VarType is VariableType.String or VariableType.WString)
        {
            var regionLen = Bit > 0 ? Bit : (rawBytes.Length - ByteOffset);
            if ((uint)ByteOffset >= (uint)rawBytes.Length || ByteOffset + regionLen > rawBytes.Length)
            {
                Quality = VariableQuality.Bad;
                return;
            }
            // 大字符串（>256B 区）用 ArrayPool 租借缓冲，避免高频更新时的 GC 压力；
            // 小字符串走 stackalloc（零分配）。256 是 S7 String(254)+头 的天然分界。
            char[]? rented = null;
            Span<char> dest = regionLen > 256
                ? (rented = ArrayPool<char>.Shared.Rent(regionLen))
                : stackalloc char[regionLen];
            try
            {
                var n = Codec.ReadString(VarType, rawBytes.Slice(ByteOffset, regionLen), dest);
                StringValue = n > 0 ? new string(dest[..n]) : string.Empty;
            }
            finally { if (rented is not null) ArrayPool<char>.Shared.Return(rented); }
            OnGood();
            return;
        }

        // 数值型：按 codec 解码（不再 switch 类型——codec 内部按 type 分发）
        var size = Codec.SizeOf(VarType);
        if (size <= 0 || (uint)(ByteOffset + size) > (uint)rawBytes.Length)
        {
            Quality = VariableQuality.Bad;
            return;
        }
        NumericValue = Codec.ReadNumber(VarType, rawBytes.Slice(ByteOffset, size));
        OnGood();
    }

    /// <summary>标记本次更新成功：刷新质量戳与时间戳。</summary>
    private void OnGood()
    {
        TimestampUtc = DateTime.UtcNow;
        Quality = VariableQuality.Good;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private bool _disposed;

    /// <summary>
    /// 取消订阅静态 <see cref="LiveVariableLocalizer.LanguageChanged"/> 事件，释放静态事件对本实例的强引用。
    /// 变量生命周期通常等于进程，Dispose 可省略；但配置热重载/动态移除变量场景下须调用，
    /// 否则静态事件阻止 GC 回收旧变量 → 内存泄漏。重复调用安全（幂等）。
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        LiveVariableLocalizer.LanguageChanged -= OnLanguageChanged;
    }
}
