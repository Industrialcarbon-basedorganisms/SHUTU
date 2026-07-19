using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace TiaOpennessWpf.Services;

/// <summary>
/// MCP 工具返回的"行格式文本"解析辅助。
/// 服务器多个工具返回形如：
///   "- 名称 [类型] (语言)"
///   "- 名称 [订货号: 6ES7 ...]"
///   "@KEY\t值"
/// 之前这些解析逻辑在 10+ 个 ViewModel 里各写一遍（规则漂移、文案改动需多处修改）。
/// 本类集中提供基础解析方法，供 VM 复用，统一协议处理点。
/// </summary>
public static class McpTextParser
{
    /// <summary>
    /// 把 MCP 返回文本按行拆分（兼容 \r\n / \r / \n），去掉空行与首尾空白。
    /// 这是各 VM 中最常见的 "(text ?? "").Replace("\r\n","\n").Split('\n')" 的等价替代。
    /// </summary>
    public static List<string> SplitLines(string? text)
    {
        var result = new List<string>();
        if (string.IsNullOrEmpty(text)) return result;
        // 兼容三种换行：先统一成 \n 再拆分。
        var norm = text!.Replace("\r\n", "\n").Replace('\r', '\n');
        foreach (var seg in norm.Split('\n'))
        {
            var line = seg.Trim();
            if (line.Length > 0) result.Add(line);
        }
        return result;
    }

    /// <summary>
    /// 解析 "- xxx [yyy] (zzz)" 形式的列表项，返回每行去前导 "- " 或 "• " 后的内容。
    /// 仅做前缀剥离，不做字段切分（字段切分因工具而异，仍由调用方按需解析）。
    /// 返回非空且以 "-"/"•"/"*" 开头的行去掉前缀后的文本。
    /// </summary>
    public static List<string> ParseListItems(string? text)
    {
        var result = new List<string>();
        foreach (var line in SplitLines(text))
        {
            var s = line.TrimStart();
            if (s.StartsWith("- ") || s.StartsWith("• ") || s.StartsWith("* "))
                result.Add(s.Substring(2).Trim());
            else if (s.Length > 0)
                result.Add(s);
        }
        return result;
    }

    /// <summary>
    /// 解析 "@KEY\t值" 或 "KEY: 值" 形式的键值块（每行一个键值对）。
    /// 适用于服务端返回的字段说明（如块属性、硬件信息）。
    /// 返回有序键值对列表（保留重复键）。
    /// </summary>
    public static List<KeyValuePair<string, string>> ParseKeyValueLines(string? text, char separator = '\t')
    {
        var result = new List<KeyValuePair<string, string>>();
        foreach (var line in SplitLines(text))
        {
            int idx = line.IndexOf(separator);
            if (idx > 0)
                result.Add(new KeyValuePair<string, string>(
                    line.Substring(0, idx).Trim(),
                    line.Substring(idx + 1).Trim()));
            else
            {
                // 兼容 "Key: Value" 形式
                int colon = line.IndexOf(':');
                if (colon > 0)
                    result.Add(new KeyValuePair<string, string>(
                        line.Substring(0, colon).Trim(),
                        line.Substring(colon + 1).Trim()));
            }
        }
        return result;
    }
}
