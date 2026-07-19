using System.IO;
using System.Xml.Linq;

namespace TiaOpennessWpf.Services;

/// <summary>
/// 项目审计服务：分析导出的块/变量表 XML，检测未使用块、地址冲突、交叉引用。
/// 完全离线，不需要 TIA Portal 连接。
/// </summary>
public static class AuditService
{
    /// <summary>扫描指定目录中的所有块 XML，找出从未被其他块调用的块。</summary>
    public static AuditResult FindUnusedBlocks(string blocksDir)
    {
        var result = new AuditResult { Category = "未使用块" };
        if (!Directory.Exists(blocksDir))
        {
            result.Summary = "目录不存在: " + blocksDir;
            return result;
        }

        // 1. 收集所有块：从 XML 内读取真实块名和类型（而非文件名）
        var blockFiles = Directory.GetFiles(blocksDir, "*.xml");
        // 块名 → (文件路径, 块类型)
        var blockMap = new Dictionary<string, BlockInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in blockFiles)
        {
            var info = ReadBlockInfo(f);
            if (info != null && !string.IsNullOrEmpty(info.Name))
                blockMap[info.Name] = info;
        }

        // 2. 扫描每个块 XML，提取它调用的所有块名（FB/FC 调用 + 背景DB引用）
        var calledNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in blockFiles)
        {
            try
            {
                foreach (var calledName in ExtractCallReferences(f))
                {
                    if (blockMap.ContainsKey(calledName))
                        calledNames.Add(calledName);
                }
            }
            catch { /* skip unparseable files */ }
        }

        // 3. 找出从未被调用的块（排除 OB —— OB 是入口点）
        foreach (var (name, info) in blockMap)
        {
            if (info.Type == BlockType.OB) continue;        // OB 是入口点，不被调用是正常的
            if (info.Type == BlockType.InstanceDB) continue; // 背景 DB 是被 FB 使用的，不算独立未使用
            if (!calledNames.Contains(name))
                result.Items.Add(new AuditItem
                {
                    Name = name,
                    Detail = $"类型: {info.TypeLabel}  文件: {Path.GetFileName(info.FilePath)}",
                    Severity = AuditSeverity.Warning,
                });
        }

        result.Summary = $"扫描 {blockMap.Count} 个块，发现 {result.Items.Count} 个未被调用的块";
        return result;
    }

    /// <summary>扫描指定目录中的变量表 XML，找出地址冲突。</summary>
    public static AuditResult FindAddressConflicts(string tagsDir)
    {
        var result = new AuditResult { Category = "地址冲突" };
        if (!Directory.Exists(tagsDir))
        {
            result.Summary = "目录不存在: " + tagsDir;
            return result;
        }

        var addrMap = new Dictionary<string, List<(string tag, string table)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in Directory.GetFiles(tagsDir, "*.xml"))
        {
            try
            {
                var data = TagTableXmlService.Import(f);
                foreach (var row in data.Rows)
                {
                    if (string.IsNullOrWhiteSpace(row.LogicalAddress)) continue;
                    if (!addrMap.ContainsKey(row.LogicalAddress))
                        addrMap[row.LogicalAddress] = new();
                    addrMap[row.LogicalAddress].Add((row.Name, data.TableName));
                }
            }
            catch { /* skip */ }
        }

        foreach (var (addr, tags) in addrMap)
        {
            if (tags.Count > 1)
            {
                result.Items.Add(new AuditItem
                {
                    Name = addr,
                    Detail = string.Join(", ", tags.Select(t => $"{t.tag}({t.table})")),
                    Severity = AuditSeverity.Error,
                });
            }
        }

        result.Summary = $"扫描 {addrMap.Count} 个地址，发现 {result.Items.Count} 处冲突";
        return result;
    }

    /// <summary>扫描变量表 XML，找出重名常量或变量。</summary>
    public static AuditResult FindDuplicateNames(string tagsDir)
    {
        var result = new AuditResult { Category = "重名变量" };
        if (!Directory.Exists(tagsDir))
        {
            result.Summary = "目录不存在: " + tagsDir;
            return result;
        }

        var nameMap = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in Directory.GetFiles(tagsDir, "*.xml"))
        {
            try
            {
                var data = TagTableXmlService.Import(f);
                foreach (var row in data.Rows)
                {
                    if (string.IsNullOrWhiteSpace(row.Name)) continue;
                    if (!nameMap.ContainsKey(row.Name))
                        nameMap[row.Name] = new();
                    nameMap[row.Name].Add(data.TableName);
                }
            }
            catch { /* skip */ }
        }

        foreach (var (name, tables) in nameMap)
        {
            if (tables.Count > 1)
            {
                result.Items.Add(new AuditItem
                {
                    Name = name,
                    Detail = "出现在: " + string.Join(", ", tables.Distinct()),
                    Severity = AuditSeverity.Warning,
                });
            }
        }

        result.Summary = $"扫描 {nameMap.Count} 个变量名，发现 {result.Items.Count} 处重名";
        return result;
    }

    /// <summary>
    /// 构建交叉引用：查找哪些块引用了指定变量/符号。
    /// 解析 XML 结构中的 &lt;Symbol&gt;&lt;Component Name="..."&gt; 精确匹配，
    /// 而非全文文本搜索（避免 Tag_1 匹配到 Tag_10）。
    /// </summary>
    public static List<CrossReferenceEntry> BuildCrossReference(string blocksDir, string searchSymbol)
    {
        var result = new List<CrossReferenceEntry>();
        if (!Directory.Exists(blocksDir) || string.IsNullOrWhiteSpace(searchSymbol))
            return result;

        foreach (var f in Directory.GetFiles(blocksDir, "*.xml"))
        {
            try
            {
                var doc = SafeXml.Load(f);
                var blockInfo = ReadBlockInfo(f);
                var blockName = blockInfo?.Name ?? Path.GetFileNameWithoutExtension(f);

                // 精确匹配：找所有 <Component Name="..."> 且 Name 等于搜索符号
                var matches = doc.Descendants()
                    .Where(e => e.Name.LocalName == "Component")
                    .Select(e => e.Attribute("Name")?.Value)
                    .Where(n => n != null && n.Equals(searchSymbol, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                if (matches.Count > 0)
                {
                    // 提取上下文：找到包含该符号的网络/编译单元标题
                    var context = ExtractSymbolContext(doc, searchSymbol);
                    result.Add(new CrossReferenceEntry
                    {
                        BlockName = blockName,
                        FilePath = f,
                        MatchCount = matches.Count,
                        Context = context,
                    });
                }
            }
            catch { /* skip */ }
        }

        return result;
    }

    // ── 实时（连上项目后）重载 ──

    /// <summary>基于实时变量表集合（来自当前连接项目）检测地址冲突。</summary>
    public static AuditResult FindAddressConflicts(List<TagTableData> tables)
    {
        var result = new AuditResult { Category = "地址冲突" };
        var addrMap = new Dictionary<string, List<(string tag, string table)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in tables)
            foreach (var row in t.Rows)
            {
                if (string.IsNullOrWhiteSpace(row.LogicalAddress)) continue;
                if (!addrMap.ContainsKey(row.LogicalAddress)) addrMap[row.LogicalAddress] = new();
                addrMap[row.LogicalAddress].Add((row.Name, t.TableName));
            }
        foreach (var (addr, tags) in addrMap)
            if (tags.Count > 1)
                result.Items.Add(new AuditItem
                {
                    Name = addr,
                    Detail = string.Join(", ", tags.Select(t => $"{t.tag}({t.table})")),
                    Severity = AuditSeverity.Error,
                });
        result.Summary = $"扫描 {addrMap.Count} 个地址，发现 {result.Items.Count} 处冲突";
        return result;
    }

    /// <summary>基于实时变量表集合（来自当前连接项目）检测重名变量。</summary>
    public static AuditResult FindDuplicateNames(List<TagTableData> tables)
    {
        var result = new AuditResult { Category = "重名变量" };
        var nameMap = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in tables)
            foreach (var row in t.Rows)
            {
                if (string.IsNullOrWhiteSpace(row.Name)) continue;
                if (!nameMap.ContainsKey(row.Name)) nameMap[row.Name] = new();
                nameMap[row.Name].Add(t.TableName);
            }
        foreach (var (name, tables_) in nameMap)
            if (tables_.Count > 1)
                result.Items.Add(new AuditItem
                {
                    Name = name,
                    Detail = "出现在: " + string.Join(", ", tables_.Distinct()),
                    Severity = AuditSeverity.Warning,
                });
        result.Summary = $"扫描 {nameMap.Count} 个变量名，发现 {result.Items.Count} 处重名";
        return result;
    }

    // ── 内部方法 ──

    /// <summary>
    /// 从块 XML 文件中提取所有被调用的块名。
    /// 三种来源：
    /// ① &lt;InstanceOfName&gt;：背景 DB 引用的 FB/工艺指令（InstanceDB → 被调用 FB）
    /// ② FlgNet &lt;Part Name="Call"&gt; 下的 &lt;Instance&gt; NameCon：LAD/SCL 块调用
    /// ③ 全局变量访问中的块名（如 "FB1".instance 形式的符号访问）
    /// </summary>
    private static List<string> ExtractCallReferences(string filePath)
    {
        var refs = new List<string>();
        try
        {
            var doc = SafeXml.Load(filePath);

            // ① InstanceDB 的 InstanceOfName：说明此 DB 是某个 FB/指令的背景
            //    → 那个 FB/指令被"使用"了
            var instanceOfNames = doc.Descendants()
                .Where(e => e.Name.LocalName == "InstanceOfName")
                .Select(e => e.Value.Trim())
                .Where(v => !string.IsNullOrEmpty(v));
            foreach (var name in instanceOfNames)
                refs.Add(name);

            // ② FlgNet 中 Part Name="Call" 的块调用
            //    结构：<Part Name="Call"><Instance NameCon="block"><Component Name="被调用的块名"/></Instance></Part>
            //    或：<Part Name="Call"><NameCon UId="..." Name="block"><Component Name="..."/></NameCon></Part>
            var callParts = doc.Descendants()
                .Where(e => e.Name.LocalName == "Part"
                    && e.Attribute("Name")?.Value == "Call");
            foreach (var callPart in callParts)
            {
                // 在 Call Part 下找 Component Name（被调用块名）
                var componentName = callPart.Descendants()
                    .Where(e => e.Name.LocalName == "Component")
                    .Select(e => e.Attribute("Name")?.Value)
                    .FirstOrDefault(n => !string.IsNullOrEmpty(n));
                if (componentName != null)
                    refs.Add(componentName);
            }

            // ③ FlgNet 中 Access Scope="MultiInstance" 或块调用实例名
            //    某些 SCL 调用导出为 <Access Scope="..." UId><Symbol><Component Name="FB_name"/></Symbol></Access>
            var blockAccessNames = doc.Descendants()
                .Where(e => e.Name.LocalName == "Access"
                    && (e.Attribute("Scope")?.Value == "MultiInstance"
                     || e.Attribute("Scope")?.Value == "InstanceCall"))
                .SelectMany(e => e.Descendants()
                    .Where(d => d.Name.LocalName == "Component")
                    .Select(d => d.Attribute("Name")?.Value))
                .Where(n => !string.IsNullOrEmpty(n));
            foreach (var name in blockAccessNames)
                refs.Add(name!);
        }
        catch { /* skip */ }
        return refs;
    }

    /// <summary>从块 XML 文件读取块信息（真实块名 + 类型），而非依赖文件名。</summary>
    private static BlockInfo? ReadBlockInfo(string filePath)
    {
        try
        {
            var doc = SafeXml.Load(filePath);
            // 找根级块元素：SW.Blocks.OB / SW.Blocks.FB / SW.Blocks.FC / SW.Blocks.GlobalDB / SW.Blocks.InstanceDB
            var blockEl = doc.Descendants().FirstOrDefault(e =>
                e.Name.LocalName == "SW.Blocks.OB"
                || e.Name.LocalName == "SW.Blocks.FB"
                || e.Name.LocalName == "SW.Blocks.FC"
                || e.Name.LocalName == "SW.Blocks.GlobalDB"
                || e.Name.LocalName == "SW.Blocks.InstanceDB");
            if (blockEl == null) return null;

            var typeName = blockEl.Name.LocalName; // "SW.Blocks.OB" 等
            var blockType = ParseBlockType(typeName);

            // 读真实块名：<AttributeList><Name>块名</Name></AttributeList>
            var name = blockEl.Element(XName.Get("AttributeList", ""))?
                .Element(XName.Get("Name", ""))?.Value.Trim() ?? "";

            return new BlockInfo
            {
                Name = name,
                Type = blockType,
                FilePath = filePath,
            };
        }
        catch { return null; }
    }

    /// <summary>将 XML 类型名解析为枚举。</summary>
    private static BlockType ParseBlockType(string typeName) => typeName switch
    {
        "SW.Blocks.OB" => BlockType.OB,
        "SW.Blocks.FB" => BlockType.FB,
        "SW.Blocks.FC" => BlockType.FC,
        "SW.Blocks.GlobalDB" => BlockType.GlobalDB,
        "SW.Blocks.InstanceDB" => BlockType.InstanceDB,
        _ => BlockType.Unknown,
    };

    /// <summary>
    /// 提取符号在块中的上下文：找包含该符号的编译单元标题/注释。
    /// 返回可读的上下文文本，而非原始 XML 标签。
    /// </summary>
    private static string ExtractSymbolContext(XDocument doc, string symbol)
    {
        var contexts = new List<string>();

        // 找包含该 Component 的 CompileUnit，取其标题/注释
        var compileUnits = doc.Descendants()
            .Where(e => e.Name.LocalName == "CompileUnit")
            .ToList();

        foreach (var unit in compileUnits)
        {
            var hasSymbol = unit.Descendants()
                .Any(e => e.Name.LocalName == "Component"
                    && e.Attribute("Name")?.Value?.Equals(symbol, StringComparison.OrdinalIgnoreCase) == true);
            if (!hasSymbol) continue;

            // 尝试取网络标题
            var title = unit.Element(XName.Get("AttributeList", ""))?
                .Element(XName.Get("Title", ""))?.Value.Trim();
            // 尝取网络注释
            var comment = unit.Element(XName.Get("AttributeList", ""))?
                .Element(XName.Get("Comment", ""))?.Value.Trim();

            var label = !string.IsNullOrEmpty(title) ? title
                      : !string.IsNullOrEmpty(comment) ? comment
                      : "网络/编译单元";
            contexts.Add($"网络: {label}");
            if (contexts.Count >= 5) break;
        }

        return contexts.Count > 0 ? string.Join("\n", contexts) : "（无网络标题信息）";
    }
}

// ── 数据模型 ──

public enum AuditSeverity { Info, Warning, Error }

public enum BlockType { OB, FB, FC, GlobalDB, InstanceDB, Unknown }

public sealed class AuditResult
{
    public string Category { get; set; } = "";
    public string Summary { get; set; } = "";
    public List<AuditItem> Items { get; set; } = new();
    /// <summary>是否有数据（用于 UI 空态判断）。</summary>
    public bool HasIssues => Items.Count > 0;
}

public sealed class AuditItem
{
    public string Name { get; set; } = "";
    public string Detail { get; set; } = "";
    public AuditSeverity Severity { get; set; }
    public string SeverityLabel => Severity switch
    {
        AuditSeverity.Error => "错误",
        AuditSeverity.Warning => "警告",
        _ => "信息",
    };
}

public sealed class CrossReferenceEntry
{
    public string BlockName { get; set; } = "";
    public string FilePath { get; set; } = "";
    public int MatchCount { get; set; }
    public string Context { get; set; } = "";
}

/// <summary>块信息（从 XML 读取的真实块名和类型）。</summary>
public sealed class BlockInfo
{
    public string Name { get; set; } = "";
    public BlockType Type { get; set; }
    public string FilePath { get; set; } = "";
    public string TypeLabel => Type switch
    {
        BlockType.OB => "OB",
        BlockType.FB => "FB",
        BlockType.FC => "FC",
        BlockType.GlobalDB => "DB",
        BlockType.InstanceDB => "背景DB",
        _ => "?",
    };
}
