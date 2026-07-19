using System.IO;
using System.Xml;
using System.Xml.Linq;

namespace TiaOpennessWpf.Services;

/// <summary>
/// TIA Portal 变量表 XML 解析与写入服务。
/// 支持 import 导出的 SW.Tags.PlcTagTable XML 格式，
/// 提供变量行级别的增删改查，并写回为 TIA Portal 可导入的 XML。
/// </summary>
public static class TagTableXmlService
{
    /// <summary>从 XML 文件导入变量行列表。</summary>
    public static TagTableData Import(string filePath)
    {
        var doc = SafeXml.Load(filePath);
        var table = doc.Descendants().First(e => e.Name.LocalName == "SW.Tags.PlcTagTable");
        var tableName = table.Element(XName.Get("AttributeList", ""))?
            .Element(XName.Get("Name", ""))?.Value ?? "未命名";

        var rows = new List<TagRow>();
        foreach (var tag in table.Descendants().Where(e => e.Name.LocalName == "SW.Tags.PlcTag"))
        {
            var attrs = tag.Element(XName.Get("AttributeList", ""));
            var row = new TagRow
            {
                Name = GetAttr(attrs, "Name"),
                DataTypeName = GetAttr(attrs, "DataTypeName"),
                LogicalAddress = GetAttr(attrs, "LogicalAddress"),
                ExternalAccessible = GetBoolAttr(attrs, "ExternalAccessible"),
                ExternalVisible = GetBoolAttr(attrs, "ExternalVisible"),
                ExternalWritable = GetBoolAttr(attrs, "ExternalWritable"),
                Comment = ExtractComment(tag),
            };
            rows.Add(row);
        }

        return new TagTableData
        {
            TableName = tableName,
            Rows = rows,
            FilePath = filePath,
        };
    }

    /// <summary>导出变量行列表为 TIA Portal 可导入的 XML 文件。</summary>
    public static void Export(TagTableData data, string filePath)
    {
        var ns = "";
        var doc = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XElement(XName.Get("Document", ns),
                new XElement(XName.Get("Engineering", ns), new XAttribute("version", "V18")),
                BuildTagTableXml(data.TableName, data.Rows, ns)
            )
        );

        var settings = new XmlWriterSettings
        {
            Encoding = System.Text.Encoding.UTF8,
            Indent = true,
            IndentChars = "  ",
        };
        using var writer = XmlWriter.Create(filePath, settings);
        doc.WriteTo(writer);
    }

    /// <summary>检测地址冲突（重复的 LogicalAddress）。</summary>
    public static List<AddressConflict> FindAddressConflicts(List<TagRow> rows)
    {
        var conflicts = new List<AddressConflict>();
        var groups = rows
            .Where(r => !string.IsNullOrWhiteSpace(r.LogicalAddress))
            .GroupBy(r => r.LogicalAddress)
            .Where(g => g.Count() > 1);

        foreach (var g in groups)
        {
            conflicts.Add(new AddressConflict
            {
                Address = g.Key,
                Tags = g.Select(r => r.Name).ToList(),
            });
        }
        return conflicts;
    }

    // ── 内部方法 ──

    private static string GetAttr(XElement? attrs, string name)
    {
        if (attrs == null) return "";
        var el = attrs.Element(XName.Get(name, ""));
        return el?.Value ?? "";
    }

    private static bool GetBoolAttr(XElement? attrs, string name)
    {
        return GetAttr(attrs, name).Equals("true", StringComparison.OrdinalIgnoreCase);
    }

    private static string ExtractComment(XElement tagEl)
    {
        // 查找 MultilingualText -> MultilingualTextItem -> Culture/Text
        var mt = tagEl.Descendants().FirstOrDefault(e => e.Name.LocalName == "MultilingualText");
        if (mt == null) return "";
        var item = mt.Descendants().FirstOrDefault(e => e.Name.LocalName == "MultilingualTextItem");
        if (item == null) return "";
        var attrs = item.Element(XName.Get("AttributeList", ""));
        return GetAttr(attrs, "Text");
    }

    private static XElement BuildTagTableXml(string tableName, List<TagRow> rows, string ns)
    {
        var table = new XElement(XName.Get("SW.Tags.PlcTagTable", ns),
            new XAttribute("ID", "0"),
            new XElement(XName.Get("AttributeList", ns),
                new XElement(XName.Get("Name", ns), tableName)),
            new XElement(XName.Get("ObjectList", ns))
        );
        var objList = table.Element(XName.Get("ObjectList", ns))!;
        int id = 1;
        foreach (var row in rows)
        {
            objList.Add(BuildTagXml(row, id, ns));
            id += 3; // 每个 tag 占 3 个 ID（tag + comment text + comment item）
        }
        return table;
    }

    private static XElement BuildTagXml(TagRow row, int startId, string ns)
    {
        var tag = new XElement(XName.Get("SW.Tags.PlcTag", ns),
            new XAttribute("ID", startId),
            new XAttribute("CompositionName", "Tags"),
            new XElement(XName.Get("AttributeList", ns),
                new XElement(XName.Get("DataTypeName", ns), row.DataTypeName),
                new XElement(XName.Get("ExternalAccessible", ns), row.ExternalAccessible.ToString().ToLower()),
                new XElement(XName.Get("ExternalVisible", ns), row.ExternalVisible.ToString().ToLower()),
                new XElement(XName.Get("ExternalWritable", ns), row.ExternalWritable.ToString().ToLower()),
                new XElement(XName.Get("LogicalAddress", ns), row.LogicalAddress),
                new XElement(XName.Get("Name", ns), row.Name)
            ),
            new XElement(XName.Get("ObjectList", ns),
                new XElement(XName.Get("MultilingualText", ns),
                    new XAttribute("ID", startId + 1),
                    new XAttribute("CompositionName", "Comment"),
                    new XElement(XName.Get("ObjectList", ns),
                        new XElement(XName.Get("MultilingualTextItem", ns),
                            new XAttribute("ID", startId + 2),
                            new XAttribute("CompositionName", "Items"),
                            new XElement(XName.Get("AttributeList", ns),
                                new XElement(XName.Get("Culture", ns), "zh-CN"),
                                new XElement(XName.Get("Text", ns), row.Comment)
                            )
                        )
                    )
                )
            )
        );
        return tag;
    }
}

// ── 数据模型 ──

public sealed class TagRow
{
    public string Name { get; set; } = "";
    public string DataTypeName { get; set; } = "";
    public string LogicalAddress { get; set; } = "";
    public string Comment { get; set; } = "";
    public bool ExternalAccessible { get; set; } = true;
    public bool ExternalVisible { get; set; } = true;
    public bool ExternalWritable { get; set; } = true;

    // 向后兼容别名（旧 VariablesView 绑定 DataType/Address/DefaultValue）
    public string DataType { get => DataTypeName; set => DataTypeName = value; }
    public string Address { get => LogicalAddress; set => LogicalAddress = value; }
    public string DefaultValue { get; set; } = "";
}

public sealed class TagTableData
{
    public string TableName { get; set; } = "";
    public List<TagRow> Rows { get; set; } = new();
    public string FilePath { get; set; } = "";
}

public sealed class AddressConflict
{
    public string Address { get; set; } = "";
    public List<string> Tags { get; set; } = new();
    public string DisplayLabel => $"{Address}: {string.Join(", ", Tags)}";
}
