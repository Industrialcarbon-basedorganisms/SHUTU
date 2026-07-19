using System.ComponentModel;
using System.Runtime.CompilerServices;
using PlcHmi.Framework.Runtime;
using PlcHmi.Net.Protocol;

namespace PlcHmi.Framework.UI.Models;

/// <summary>
/// 设备控制点位项（用于 DeviceControlView 显示和操作）。
/// 从 VariableStore 中按 Semantic 筛选的可控点位构建。
/// 实现 INPC 供数值输入框双向绑定。
/// </summary>
public sealed class ControlPointItem : INotifyPropertyChanged
{
    /// <summary>变量全局键（"设备键.变量名"）。</summary>
    public string Key { get; }

    /// <summary>显示名（点位名，如 "接料" "6#阀"）。</summary>
    public string DisplayName { get; }

    /// <summary>所属分组（"设备控制" / "阀门控制" / "设定值"，用于 UI 分卡片显示）。</summary>
    public string Group { get; }

    /// <summary>写入类型：Bit=按位写（Bool 变量），Number=按数值写（Real/Word 等变量）。</summary>
    public WriteType Type { get; }

    /// <summary>关联的活变量（用于实时显示当前值；可能为 null）。</summary>
    public LiveVariable? Variable { get; }

    /// <summary>注释/说明（如阀门的安装位置注释）。</summary>
    public string? Comment { get; }

    private string _inputValue = string.Empty;

    /// <summary>
    /// 用户输入的数值文本（仅 Number 类型用）。
    /// 双向绑定到 UI 输入框，初始值为当前变量值。
    /// </summary>
    public string InputValue
    {
        get => _inputValue;
        set { _inputValue = value; OnPropertyChanged(); }
    }

    public ControlPointItem(string key, string displayName, string group, WriteType type,
        LiveVariable? variable = null, string? comment = null)
    {
        Key = key;
        DisplayName = displayName;
        Group = group;
        Type = type;
        Variable = variable;
        Comment = comment;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
