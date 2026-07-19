using System.IO;
using System.Xml;
using System.Xml.Linq;

namespace TiaOpennessWpf.Services;

/// <summary>
/// XML 安全读取辅助：统一禁用 DTD 解析与外部实体解析，防止 XXE / Billion Laughs 攻击。
/// 解析用户/外部提供的 XML（导入文件、审计、快照 diff 等）时应一律走本类，
/// 而非直接调用 XDocument.Load（默认可能解析 DTD）。
/// </summary>
public static class SafeXml
{
    /// <summary>安全地读取 XML 文件，返回 XDocument（禁用 DTD 与外部实体）。</summary>
    public static XDocument Load(string path)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
        };
        using var reader = XmlReader.Create(path, settings);
        return XDocument.Load(reader);
    }

    /// <summary>安全地从文本流读取 XML（禁用 DTD 与外部实体）。</summary>
    public static XDocument Load(Stream stream)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
        };
        using var reader = XmlReader.Create(stream, settings);
        return XDocument.Load(reader);
    }

    /// <summary>安全地解析 XML 字符串（禁用 DTD 与外部实体）。</summary>
    public static XDocument Parse(string xml)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
        };
        using var reader = XmlReader.Create(new StringReader(xml), settings);
        return XDocument.Load(reader);
    }
}
