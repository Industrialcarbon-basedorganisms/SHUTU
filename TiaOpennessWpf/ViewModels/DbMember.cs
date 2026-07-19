namespace TiaOpennessWpf.ViewModels;

/// <summary>数据块成员行（用于 DB 编辑网格）。</summary>
public sealed class DbMember
{
    public string Name { get; set; } = string.Empty;
    public string Datatype { get; set; } = "Int";
    public string DefaultValue { get; set; } = string.Empty;
    public string Comment { get; set; } = string.Empty;
}
