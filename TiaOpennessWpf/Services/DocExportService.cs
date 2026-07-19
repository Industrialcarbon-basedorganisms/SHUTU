using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ClosedXML.Excel;
using TiaOpennessWpf.Services;

namespace TiaOpennessWpf.Services;

/// <summary>
/// 文档导出服务：将变量表、硬件配置、块清单导出为 CSV 或 Excel(xlsx)。
/// 离线部分基于已导出的 XML 文件；硬件配置需 MCP 在线拉取后解析。
/// </summary>
public static class DocExportService
{
    // ── 变量表导出 ──

    /// <summary>导出变量表为 CSV。</summary>
    public static void ExportTagTableToCsv(TagTableData data, string filePath)
    {
        var rows = new List<string[]>
        {
            new[] { "名称", "数据类型", "地址", "注释", "可访问", "可见", "可写" },
        };
        foreach (var r in data.Rows)
        {
            rows.Add(new[]
            {
                r.Name, r.DataTypeName, r.LogicalAddress, r.Comment,
                r.ExternalAccessible.ToString(), r.ExternalVisible.ToString(), r.ExternalWritable.ToString(),
            });
        }
        CsvService.WriteCsv(rows, filePath);
    }

    /// <summary>导出单张变量表为 Excel（带格式：表头加粗、冻结首行、自动列宽）。</summary>
    public static void ExportTagTableToExcel(TagTableData data, string filePath)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet(SafeSheetName(data.TableName));
        FillTagTableWorksheet(ws, data);
        wb.SaveAs(filePath);
    }

    /// <summary>
    /// 把全部变量表导出到同一个 Excel 文件，每张表作为一个选项卡（worksheet）。
    /// 选项卡名取变量表名，自动去重（同名时追加序号）。
    /// </summary>
    public static void ExportAllTagTablesToExcel(List<TagTableData> tables, string filePath)
    {
        using var wb = new XLWorkbook();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var data in tables)
        {
            var baseName = SafeSheetName(string.IsNullOrWhiteSpace(data.TableName) ? "变量表" : data.TableName);
            var sheetName = baseName;
            int dup = 1;
            // 逐次递增后缀保证每次迭代产生不同名称 → 必定终止（Excel 选项卡名上限 31）
            while (!used.Add(sheetName))
            {
                var suffix = "_" + (++dup);
                var maxBase = 31 - suffix.Length;
                var trimmed = baseName.Length > maxBase ? baseName[..maxBase] : baseName;
                sheetName = trimmed + suffix;
            }
            var ws = wb.AddWorksheet(sheetName);
            FillTagTableWorksheet(ws, data);
        }
        wb.SaveAs(filePath);
    }

    /// <summary>向 worksheet 填充一张变量表：标题 + 表头 + 数据行 + 通用样式。</summary>
    private static void FillTagTableWorksheet(IXLWorksheet ws, TagTableData data)
    {
        // 标题行
        ws.Cell(1, 1).Value = "变量表: " + data.TableName;
        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Cell(1, 1).Style.Font.FontSize = 14;
        ws.Range(1, 1, 1, 7).Merge();

        // 表头
        var headers = new[] { "名称", "数据类型", "地址", "注释", "可访问", "可见", "可写" };
        for (int i = 0; i < headers.Length; i++)
        {
            var cell = ws.Cell(2, i + 1);
            cell.Value = headers[i];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#4F46E5");
            cell.Style.Font.FontColor = XLColor.White;
        }

        // 数据行
        for (int r = 0; r < data.Rows.Count; r++)
        {
            var row = data.Rows[r];
            ws.Cell(r + 3, 1).Value = row.Name;
            ws.Cell(r + 3, 2).Value = row.DataTypeName;
            ws.Cell(r + 3, 3).Value = row.LogicalAddress;
            ws.Cell(r + 3, 4).Value = row.Comment;
            ws.Cell(r + 3, 5).Value = row.ExternalAccessible;
            ws.Cell(r + 3, 6).Value = row.ExternalVisible;
            ws.Cell(r + 3, 7).Value = row.ExternalWritable;
        }

        StyleTable(ws, data.Rows.Count + 2);
    }

    // ── 硬件清单导出 ──

    /// <summary>解析 tia_list_hardware_config 返回的文本树为结构化硬件条目。</summary>
    public static List<HardwareEntry> ParseHardwareConfig(string textTree)
    {
        var entries = new List<HardwareEntry>();
        if (string.IsNullOrWhiteSpace(textTree)) return entries;

        string currentDevice = "";
        foreach (var line in textTree.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0) continue;

            // [设备] XXX
            if (trimmed.StartsWith("[设备]"))
            {
                currentDevice = trimmed.Substring("[设备]".Length).Trim();
                continue;
            }

            // MCP 实际输出格式: "- [槽0] 模块名 (内置) (未插入)  订货号: XXX"
            // 注意: 行首有 "- " 前缀，需要去掉再匹配
            if (trimmed.Contains("[槽"))
            {
                var entry = new HardwareEntry { Device = currentDevice };
                var bracketStart = trimmed.IndexOf("[槽");
                var bracketEnd = trimmed.IndexOf(']', bracketStart);
                if (bracketEnd > bracketStart)
                    entry.Slot = "槽" + trimmed.Substring(bracketStart + 2, bracketEnd - bracketStart - 2);

                var rest = trimmed.Substring(bracketEnd + 1).Trim();

                // 提取订货号（MCP 格式: "  订货号: XXX"，两个空格）
                var orderIdx = rest.IndexOf("订货号:");
                if (orderIdx >= 0)
                {
                    var moduleName = rest.Substring(0, orderIdx).Trim();
                    // 去掉尾部标记
                    moduleName = moduleName.Replace("(未插入)", "").Replace("(内置)", "").Trim();
                    entry.Module = moduleName;
                    entry.ArticleNumber = rest.Substring(orderIdx + "订货号:".Length).Trim();
                }
                else
                {
                    entry.Module = rest.Replace("(未插入)", "").Replace("(内置)", "").Trim();
                }

                entries.Add(entry);
            }

            // 地址: XXX（MCP 缩进输出，Trim 后为 "地址: XXX"）
            if (trimmed.StartsWith("地址:") && entries.Count > 0)
            {
                entries[^1].Address = trimmed.Substring("地址:".Length).Trim();
            }
        }

        return entries;
    }

    /// <summary>导出硬件清单为 CSV。</summary>
    public static void ExportHardwareToCsv(List<HardwareEntry> entries, string filePath)
    {
        var rows = new List<string[]>
        {
            new[] { "设备", "插槽", "模块", "订货号", "地址" },
        };
        foreach (var e in entries)
            rows.Add(new[] { e.Device, e.Slot, e.Module, e.ArticleNumber, e.Address });
        CsvService.WriteCsv(rows, filePath);
    }

    /// <summary>导出硬件清单为 Excel。</summary>
    public static void ExportHardwareToExcel(List<HardwareEntry> entries, string filePath)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("硬件清单");

        ws.Cell(1, 1).Value = "硬件配置清单";
        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Cell(1, 1).Style.Font.FontSize = 14;
        ws.Range(1, 1, 1, 5).Merge();

        var headers = new[] { "设备", "插槽", "模块", "订货号", "地址" };
        for (int i = 0; i < headers.Length; i++)
        {
            var cell = ws.Cell(2, i + 1);
            cell.Value = headers[i];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#4F46E5");
            cell.Style.Font.FontColor = XLColor.White;
        }

        for (int r = 0; r < entries.Count; r++)
        {
            ws.Cell(r + 3, 1).Value = entries[r].Device;
            ws.Cell(r + 3, 2).Value = entries[r].Slot;
            ws.Cell(r + 3, 3).Value = entries[r].Module;
            ws.Cell(r + 3, 4).Value = entries[r].ArticleNumber;
            ws.Cell(r + 3, 5).Value = entries[r].Address;
        }

        StyleTable(ws, entries.Count + 2);
        wb.SaveAs(filePath);
    }

    // ── 块清单导出 ──

    /// <summary>扫描 blocks 目录，提取块清单（块名/类型/编程语言）。</summary>
    public static List<BlockSummary> ScanBlockSummaries(string blocksDir)
    {
        var summaries = new List<BlockSummary>();
        if (!Directory.Exists(blocksDir)) return summaries;

        foreach (var f in Directory.GetFiles(blocksDir, "*.xml"))
        {
            try
            {
                var doc = SafeXml.Load(f);
                var blockEl = doc.Descendants().FirstOrDefault(e =>
                    e.Name.LocalName == "SW.Blocks.OB"
                    || e.Name.LocalName == "SW.Blocks.FB"
                    || e.Name.LocalName == "SW.Blocks.FC"
                    || e.Name.LocalName == "SW.Blocks.GlobalDB"
                    || e.Name.LocalName == "SW.Blocks.InstanceDB");
                if (blockEl == null) continue;

                var name = blockEl.Element(XName.Get("AttributeList", ""))?
                    .Element(XName.Get("Name", ""))?.Value.Trim() ?? Path.GetFileNameWithoutExtension(f);
                var typeName = blockEl.Name.LocalName; // SW.Blocks.OB 等
                var lang = blockEl.Element(XName.Get("AttributeList", ""))?
                    .Element(XName.Get("ProgrammingLanguage", ""))?.Value.Trim() ?? "?";

                summaries.Add(new BlockSummary
                {
                    Name = name,
                    BlockType = typeName.Split('.').LastOrDefault() ?? "?",
                    Language = lang,
                    FileName = Path.GetFileName(f),
                });
            }
            catch { /* skip */ }
        }

        return summaries;
    }

    /// <summary>导出块清单为 CSV。</summary>
    public static void ExportBlocksToCsv(List<BlockSummary> blocks, string filePath)
    {
        var rows = new List<string[]>
        {
            new[] { "块名", "类型", "编程语言", "文件名" },
        };
        foreach (var b in blocks)
            rows.Add(new[] { b.Name, b.BlockType, b.Language, b.FileName });
        CsvService.WriteCsv(rows, filePath);
    }

    /// <summary>导出块清单为 Excel。</summary>
    public static void ExportBlocksToExcel(List<BlockSummary> blocks, string filePath)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("块清单");

        ws.Cell(1, 1).Value = "程序块清单";
        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Cell(1, 1).Style.Font.FontSize = 14;
        ws.Range(1, 1, 1, 4).Merge();

        var headers = new[] { "块名", "类型", "编程语言", "文件名" };
        for (int i = 0; i < headers.Length; i++)
        {
            var cell = ws.Cell(2, i + 1);
            cell.Value = headers[i];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#4F46E5");
            cell.Style.Font.FontColor = XLColor.White;
        }

        for (int r = 0; r < blocks.Count; r++)
        {
            ws.Cell(r + 3, 1).Value = blocks[r].Name;
            ws.Cell(r + 3, 2).Value = blocks[r].BlockType;
            ws.Cell(r + 3, 3).Value = blocks[r].Language;
            ws.Cell(r + 3, 4).Value = blocks[r].FileName;
        }

        StyleTable(ws, blocks.Count + 2);
        wb.SaveAs(filePath);
    }

    // ── 实时拉取解析（来自 MCP tia_list_* 文本，连上项目后导出）──

    /// <summary>解析 tia_list_tag_tables 返回的文本，提取变量表名称列表。</summary>
    public static List<string> ParseTagTableNames(string text)
    {
        var names = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return names;
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var t = raw.Trim();
            if (t.StartsWith("- ")) names.Add(t.Substring(2).Trim());
        }
        return names;
    }

    /// <summary>解析 tia_list_tags 返回的文本为结构化变量表数据。
    /// 行格式：<c>- 名  [类型] @ 地址  // 注释</c>（地址/注释可缺省）。</summary>
    public static TagTableData ParseTagsList(string text, string tableName)
    {
        var data = new TagTableData { TableName = tableName };
        if (string.IsNullOrWhiteSpace(text)) return data;
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (!line.StartsWith("- ")) continue;
            line = line.Substring(2).Trim();

            string name = line, type = "", address = "", comment = "";
            // 注释（// 之后）
            var ci = line.LastIndexOf("//");
            if (ci >= 0) { comment = line.Substring(ci + 2).Trim(); line = line.Substring(0, ci).Trim(); }
            // 地址（ @ 之后）
            var ai = line.LastIndexOf(" @ ");
            if (ai >= 0) { address = line.Substring(ai + 3).Trim(); line = line.Substring(0, ai).Trim(); }
            // 类型 [..]
            var bi = line.IndexOf('[');
            var ei = line.IndexOf(']');
            if (bi >= 0 && ei > bi)
            {
                type = line.Substring(bi + 1, ei - bi - 1).Trim();
                line = line.Substring(0, bi).Trim();
            }
            name = line.Trim();
            if (string.IsNullOrWhiteSpace(name)) continue;

            data.Rows.Add(new TagRow
            {
                Name = name,
                DataTypeName = type,
                LogicalAddress = address,
                Comment = comment,
            });
        }
        return data;
    }

    /// <summary>解析 tia_list_blocks 返回的文本为块清单。
    /// 行格式：<c>- 块名 [类型] (语言)</c>。类型映射与「块清单」页一致。</summary>
    private static readonly Regex BlockLineRegex = new(@"^-\s+(\S+)\s+\[(\S+)\]\s+\((\S+)\)", RegexOptions.Compiled);

    public static List<BlockSummary> ParseBlocksList(string text)
    {
        var blocks = new List<BlockSummary>();
        if (string.IsNullOrWhiteSpace(text)) return blocks;
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var m = BlockLineRegex.Match(raw.Trim());
            if (m.Success)
                blocks.Add(new BlockSummary
                {
                    Name = m.Groups[1].Value,
                    BlockType = MapBlockType(m.Groups[2].Value),
                    Language = m.Groups[3].Value,
                });
        }
        return blocks;
    }

    /// <summary>从 .NET 块类型名映射到简称（与 BlocksViewModel.MapTypeName 一致）。</summary>
    private static string MapBlockType(string dotNetType) => dotNetType switch
    {
        "PlcFunctionalBlock" => "FB",
        "PlcFunction" => "FC",
        "PlcOrganizationBlock" => "OB",
        "PlcDataBlock" => "DB",
        _ => dotNetType.Length > 4 ? dotNetType[..4] : dotNetType
    };

    // ── 内部辅助 ──

    /// <summary>通用表格样式：冻结表头、自动列宽、边框。</summary>
    private static void StyleTable(IXLWorksheet ws, int totalRows)
    {
        // 冻结前两行（标题+表头）
        ws.SheetView.FreezeRows(2);
        // 自动列宽
        ws.Columns().AdjustToContents();
        // 数据行边框
        if (totalRows > 2)
        {
            var lastCol = ws.LastColumnUsed()?.ColumnNumber() ?? 7;
            var range = ws.Range(2, 1, totalRows, lastCol);
            range.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
            range.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
            range.Style.Border.SetOutsideBorderColor(XLColor.LightGray);
            range.Style.Border.SetInsideBorderColor(XLColor.LightGray);
        }
    }

    /// <summary>Excel Sheet 名安全化（去除非法字符，限长 31）。</summary>
    private static string SafeSheetName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Sheet1";
        var safe = name.Replace('\\', '_').Replace('/', '_').Replace('?', '_')
                       .Replace('*', '_').Replace('[', '_').Replace(']', '_').Replace(':', '_');
        return safe.Length > 31 ? safe[..31] : safe;
    }
}

// ── 数据模型 ──

public sealed class HardwareEntry
{
    public string Device { get; set; } = "";
    public string Slot { get; set; } = "";
    public string Module { get; set; } = "";
    public string ArticleNumber { get; set; } = "";
    public string Address { get; set; } = "";
}

public sealed class BlockSummary
{
    public string Name { get; set; } = "";
    public string BlockType { get; set; } = "";
    public string Language { get; set; } = "";
    public string FileName { get; set; } = "";
}
