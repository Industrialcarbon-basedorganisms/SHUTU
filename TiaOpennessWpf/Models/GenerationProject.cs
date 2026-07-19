using System.Collections.ObjectModel;
using System.Text.Json.Serialization;

namespace TiaOpennessWpf.Models;

/// <summary>程序块类型（对应 Openness 创建工具）。</summary>
public enum BlockKind
{
    FB,
    FC,
    OB,
    DB,
    XmlImport,
}

/// <summary>单个变量。</summary>
public sealed class GenTag
{
    public string Name { get; set; } = string.Empty;
    public string DataType { get; set; } = "Bool";
    public string Address { get; set; } = string.Empty;
    public string DefaultValue { get; set; } = string.Empty;
    public string Comment { get; set; } = string.Empty;
}

/// <summary>一张变量表及其变量。</summary>
public sealed class GenTagTable
{
    public string Name { get; set; } = "Tag_table_1";
    public ObservableCollection<GenTag> Tags { get; set; } = new();
}

/// <summary>全局 DB 的一个成员。</summary>
public sealed class GenDbMember
{
    public string Name { get; set; } = string.Empty;
    public string Datatype { get; set; } = "Real";
    public string DefaultValue { get; set; } = string.Empty;
    public string Comment { get; set; } = string.Empty;
}

/// <summary>一个程序块（FB/FC/OB 的 SCL 源码，DB 的成员列表，或 XmlImport 的完整 Openness XML）。</summary>
public sealed class GenBlock
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public BlockKind Kind { get; set; } = BlockKind.FB;

    public string Name { get; set; } = "MotorCtrl";
    public int? Number { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Comment { get; set; } = string.Empty;
    public string Author { get; set; } = string.Empty;

    /// <summary>FB/FC/OB 的 SCL 源码，或 XmlImport 的完整 Openness(SimaticML) XML。</summary>
    public string Source { get; set; } = string.Empty;

    public ObservableCollection<GenDbMember> Members { get; set; } = new();
}

/// <summary>程序生成工程：可离线编辑并保存为 JSON，连接 TIA 后一键生成。</summary>
public sealed class GenerationProject
{
    public string Version { get; set; } = "1.0";
    public string PlcName { get; set; } = string.Empty;
    public List<GenTagTable> TagTables { get; set; } = new();
    public List<GenBlock> Blocks { get; set; } = new();
}
