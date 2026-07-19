namespace TiaOpennessWpf.ViewModels;

/// <summary>
/// UDT 成员模型：表格里的一行，对应 SCL STRUCT 里的一个成员变量。
/// 用户在表格里填这些字段，由 UdtViewModel.BuildScl 自动拼成 SCL 源码。
/// </summary>
public sealed class UdtMember : ViewModelBase
{
    private string _name = "";
    private string _dataType = "Bool";
    private string _arraySize = "";
    private string _initialValue = "";
    private string _comment = "";

    /// <summary>成员名（如 Cmd / OpenFB / Speed）。</summary>
    public string Name
    {
        get => _name;
        set => Set(ref _name, value);
    }

    /// <summary>数据类型（如 Bool/Int/Real/String[20]/已有 UDT 名）。</summary>
    public string DataType
    {
        get => _dataType;
        set => Set(ref _dataType, value);
    }

    /// <summary>数组大小（可选）。如 "0..9" 或 "10"，空=非数组。</summary>
    public string ArraySize
    {
        get => _arraySize;
        set => Set(ref _arraySize, value);
    }

    /// <summary>初始值（可选，如 100 / TRUE / 1.5）。仅标量生效。</summary>
    public string InitialValue
    {
        get => _initialValue;
        set => Set(ref _initialValue, value);
    }

    /// <summary>注释（可选，生成 SCL 行注释 // 注释）。</summary>
    public string Comment
    {
        get => _comment;
        set => Set(ref _comment, value);
    }
}
