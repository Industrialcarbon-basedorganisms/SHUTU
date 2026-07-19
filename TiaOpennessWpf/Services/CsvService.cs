using System.IO;
using System.Text;

namespace TiaOpennessWpf.Services;

/// <summary>
/// CSV 读写服务（零依赖，手写解析器）。
/// 处理引号转义、逗号分隔、换行等 RFC 4180 兼容格式。
/// 导入导出共用。
/// </summary>
public static class CsvService
{
    /// <summary>
    /// 解析 CSV 文本为行集合（每行是字段数组）。
    /// 支持引号包裹的字段、字段内逗号、字段内换行、双引号转义。
    /// </summary>
    public static List<string[]> ParseCsv(string content)
    {
        var rows = new List<string[]>();
        if (string.IsNullOrEmpty(content)) return rows;

        var currentRow = new List<string>();
        var currentField = new StringBuilder();
        var inQuotes = false;
        var fieldStarted = false;

        for (int i = 0; i < content.Length; i++)
        {
            char c = content[i];

            if (inQuotes)
            {
                if (c == '"')
                {
                    // 双引号转义
                    if (i + 1 < content.Length && content[i + 1] == '"')
                    {
                        currentField.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    currentField.Append(c);
                }
            }
            else
            {
                if (c == '"')
                {
                    inQuotes = true;
                    fieldStarted = true;
                }
                else if (c == ',')
                {
                    currentRow.Add(currentField.ToString());
                    currentField.Clear();
                    fieldStarted = false;
                }
                else if (c == '\r')
                {
                    // \r\n 或 \r 换行：跳过 \r，\n 会处理
                    if (i + 1 < content.Length && content[i + 1] == '\n') i++;
                    currentRow.Add(currentField.ToString());
                    currentField.Clear();
                    rows.Add(currentRow.ToArray());
                    currentRow.Clear();
                    fieldStarted = false;
                }
                else if (c == '\n')
                {
                    currentRow.Add(currentField.ToString());
                    currentField.Clear();
                    rows.Add(currentRow.ToArray());
                    currentRow.Clear();
                    fieldStarted = false;
                }
                else
                {
                    currentField.Append(c);
                    fieldStarted = true;
                }
            }
        }

        // 处理最后一行（文件末尾无换行的情况）
        if (fieldStarted || currentField.Length > 0 || currentRow.Count > 0)
        {
            currentRow.Add(currentField.ToString());
            rows.Add(currentRow.ToArray());
        }

        return rows;
    }

    /// <summary>从文件读取并解析 CSV。</summary>
    public static List<string[]> ReadCsv(string filePath)
    {
        return ParseCsv(File.ReadAllText(filePath, DetectEncoding(filePath)));
    }

    /// <summary>将行集合写入 CSV 文件（含表头行）。</summary>
    public static void WriteCsv(List<string[]> rows, string filePath)
    {
        var sb = new StringBuilder();
        foreach (var row in rows)
        {
            sb.AppendLine(string.Join(",", row.Select(EscapeField)));
        }
        // 带 BOM 的 UTF-8：Excel 双击打开 CSV 时默认按 ANSI/GBK 解析无 BOM 文件导致中文乱码，
        // 写 BOM 让 Excel 正确识别为 UTF-8。
        File.WriteAllText(filePath, sb.ToString(), new UTF8Encoding(true));
    }

    /// <summary>转义单个字段：含逗号/引号/换行时用双引号包裹。</summary>
    public static string EscapeField(string field)
    {
        if (string.IsNullOrEmpty(field)) return "";
        if (field.Contains(',') || field.Contains('"') || field.Contains('\n') || field.Contains('\r'))
            return "\"" + field.Replace("\"", "\"\"") + "\"";
        return field;
    }

    /// <summary>简单检测文件编码：有 BOM 用 BOM，否则 UTF-8。</summary>
    private static Encoding DetectEncoding(string filePath)
    {
        using var fs = File.OpenRead(filePath);
        if (fs.Length >= 3 && fs.ReadByte() == 0xEF && fs.ReadByte() == 0xBB && fs.ReadByte() == 0xBF)
            return Encoding.UTF8;
        return new UTF8Encoding(false); // UTF-8 without BOM
    }
}
