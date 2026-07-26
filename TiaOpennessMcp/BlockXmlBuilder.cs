using System;
using System.Collections.Generic;
using System.Text;
using System.Xml;

namespace TiaOpennessMcp
{
    /// <summary>
    /// Builds the TIA Portal Openness (SimaticML) XML documents used to create
    /// data blocks and SCL blocks (FB / FC / OB) via BlockGroup.Blocks.Import().
    /// </summary>
    public static class BlockXmlBuilder
    {
        // 文档声明的 Engineering 版本跟随实际加载的 Openness 内核（硬编码 V18 会让 V16/V17 拒收导入）。
        private static string EngineeringVersion => OpennessVersionPreference.EngineeringVersionString;

        public static string BuildGlobalDb(string name, int? number, bool optimized,
            List<(string Name, string Datatype, string DefaultValue, string Comment)> members)
        {
            var sb = new StringBuilder();
            sb.AppendLine(@"<?xml version=""1.0"" encoding=""utf-8""?>");
            sb.AppendLine("<Document>");
            sb.AppendLine("  <Engineering version=\"" + EngineeringVersion + "\" />");
            sb.AppendLine(DocumentInfo());
            // 依据手册第 6 章 SimaticML 导入示例（如手册页 1595 的 SW.Blocks.GlobalDB 示例）：
            // 关键结构：
            //   1) <Interface> 在 <AttributeList> 内部，而非 AttributeList 的同级元素。
            //   2) <Sections> 不带 xmlns 命名空间；手册所有 DB 示例均为纯元素。
            //   3) <ObjectList> 必须含 Comment 与 Title 两个 MultilingualText（不能空）。
            //   4) 只有「可被其它对象引用的独立组合对象」才需要 ID 属性（如块根 SW.Blocks.* ID="0"、
            //      MultilingualText / CompileUnit / MultilingualTextItem）；Interface/Sections/Section/Member 不得带 ID。
            sb.AppendLine("  <SW.Blocks.GlobalDB ID=\"0\">");
            sb.AppendLine("    <AttributeList>");
            // Interface 在 AttributeList 内（手册 1595-1596）
            sb.AppendLine("      <Interface>");
            sb.AppendLine("        <Sections>");
            sb.AppendLine("          <Section Name=\"Static\">");
            foreach (var m in members ?? new List<(string, string, string, string)>())
            {
                string dt = Escape(m.Datatype);
                string nm = Escape(m.Name);
                bool hasDefault = !string.IsNullOrWhiteSpace(m.DefaultValue);
                bool hasComment = !string.IsNullOrWhiteSpace(m.Comment);
                bool hasAttr = hasDefault || hasComment;
                if (hasAttr)
                {
                    sb.AppendLine("            <Member Name=\"" + nm + "\" Datatype=\"" + dt + "\">");
                    // DefaultValue 位于 Member > AttributeList 内（手册约定）
                    if (hasDefault)
                    {
                        sb.AppendLine("              <AttributeList>");
                        sb.AppendLine("                <DefaultValue>" + Escape(m.DefaultValue) + "</DefaultValue>");
                        sb.AppendLine("              </AttributeList>");
                    }
                    // Comment 是 Member 的直接子元素（非 AttributeList 内），用 MultiLanguageText 包装（手册页 1599 ArrayDB 示例）
                    if (hasComment)
                    {
                        sb.AppendLine("              <Comment>");
                        sb.AppendLine("                <MultiLanguageText Lang=\"zh-CN\">" + Escape(m.Comment) + "</MultiLanguageText>");
                        sb.AppendLine("              </Comment>");
                    }
                    sb.AppendLine("            </Member>");
                }
                else
                {
                    sb.AppendLine("            <Member Name=\"" + nm + "\" Datatype=\"" + dt + "\" />");
                }
            }
            sb.AppendLine("          </Section>");
            sb.AppendLine("        </Sections>");
            sb.AppendLine("      </Interface>");
            sb.AppendLine("      <MemoryLayout>" + (optimized ? "Optimized" : "Standard") + "</MemoryLayout>");
            sb.AppendLine("      <Name>" + Escape(name) + "</Name>");
            if (number.HasValue)
                sb.AppendLine("      <Number>" + number.Value + "</Number>");
            sb.AppendLine("      <ProgrammingLanguage>DB</ProgrammingLanguage>");
            sb.AppendLine("    </AttributeList>");
            // ObjectList 不能为空；手册要求 GlobalDB 至少含 Comment 与 Title（页 1595-1596）
            sb.AppendLine("    <ObjectList>");
            sb.AppendLine("      <MultilingualText ID=\"1\" CompositionName=\"Comment\">");
            sb.AppendLine("        <ObjectList>");
            sb.AppendLine("          <MultilingualTextItem ID=\"2\" CompositionName=\"Items\">");
            sb.AppendLine("            <AttributeList>");
            sb.AppendLine("              <Culture>zh-CN</Culture>");
            sb.AppendLine("              <Text />");
            sb.AppendLine("            </AttributeList>");
            sb.AppendLine("          </MultilingualTextItem>");
            sb.AppendLine("        </ObjectList>");
            sb.AppendLine("      </MultilingualText>");
            sb.AppendLine("      <MultilingualText ID=\"3\" CompositionName=\"Title\">");
            sb.AppendLine("        <ObjectList>");
            sb.AppendLine("          <MultilingualTextItem ID=\"4\" CompositionName=\"Items\">");
            sb.AppendLine("            <AttributeList>");
            sb.AppendLine("              <Culture>zh-CN</Culture>");
            sb.AppendLine("              <Text />");
            sb.AppendLine("            </AttributeList>");
            sb.AppendLine("          </MultilingualTextItem>");
            sb.AppendLine("        </ObjectList>");
            sb.AppendLine("      </MultilingualText>");
            sb.AppendLine("    </ObjectList>");
            sb.AppendLine("  </SW.Blocks.GlobalDB>");
            sb.AppendLine("</Document>");
            return sb.ToString();
        }

        private static string DocumentInfo()
        {
            return
@"  <DocumentInfo>
    <Created>" + DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ") + @"</Created>
    <ExportSetting>None</ExportSetting>
    <InstalledProducts>
      <Product>
        <DisplayName>Totally Integrated Automation Portal</DisplayName>
        <DisplayVersion>" + EngineeringVersion + @"</DisplayVersion>
      </Product>
      <Product>
        <DisplayName>STEP 7 Professional</DisplayName>
        <DisplayVersion>" + EngineeringVersion + @"</DisplayVersion>
      </Product>
    </InstalledProducts>
  </DocumentInfo>";
        }

        private static string Escape(string value)
        {
            if (string.IsNullOrEmpty(value))
                return value;
            // 用 SecurityElement.Escape 静态方法替代每次 new XmlDocument 的实现，
            // 功能等价（转义 <>&'"），但零分配，避免 LAD 块构建中数百次调用的 GC 压力。
            return System.Security.SecurityElement.Escape(value);
        }

        // CDATA cannot contain the sequence "]]>". Split it to keep the XML well-formed.
        private static string SafeCData(string source)
        {
            return (source ?? "").Replace("]]>", "]] >");
        }
    }
}
