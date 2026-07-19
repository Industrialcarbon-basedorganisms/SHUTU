using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Windows.Media;

namespace TiaOpennessWpf.Helpers;

/// <summary>
/// XML 语法高亮解析器。
/// 将 XML 文本解析为着色片段列表，供 RichTextBox 渲染。
/// </summary>
public static class XmlSyntaxHighlighter
{
    // ── 颜色定义（VS Code Dark+ 风格） ──
    public static readonly SolidColorBrush TagBrush       = new(Color.FromRgb(0x56, 0x9C, 0xD6)); // 蓝 — 标签名
    public static readonly SolidColorBrush AttrNameBrush   = new(Color.FromRgb(0x9C, 0xDC, 0xFE)); // 浅蓝 — 属性名
    public static readonly SolidColorBrush AttrValueBrush  = new(Color.FromRgb(0xCE, 0x91, 0x78)); // 橙 — 属性值
    public static readonly SolidColorBrush CommentBrush    = new(Color.FromRgb(0x6A, 0x99, 0x55)); // 绿 — 注释
    public static readonly SolidColorBrush XmlDeclBrush     = new(Color.FromRgb(0x80, 0x80, 0x80)); // 灰 — XML 声明
    public static readonly SolidColorBrush BracketBrush    = new(Color.FromRgb(0x80, 0x80, 0x80)); // 灰 — 尖括号/等号
    public static readonly SolidColorBrush TextBrush       = new(Color.FromRgb(0xD4, 0xD4, 0xD4)); // 默认文本

    /// <summary>着色片段</summary>
    public readonly struct Span(int start, int length, Brush brush)
    {
        public int Start { get; } = start;
        public int Length { get; } = length;
        public Brush Brush { get; } = brush;
    }

    /// <summary>
    /// 解析 XML 文本，返回着色片段列表。
    /// 使用状态机扫描，按优先级匹配：注释 → CDATA → 处理指令 → 标签结构 → 属性。
    /// </summary>
    public static List<Span> Tokenize(string source)
    {
        var spans = new List<Span>();
        if (string.IsNullOrEmpty(source)) return spans;

        // 正则：一次性匹配所有 XML 结构
        var regex = new Regex(
            @"(?<comment><!--[\s\S]*?-->)" +                    // 注释
            @"|(?<cdata><!\[CDATA\[[\s\S]*?\]\]>)" +            // CDATA
            @"|(?<procinst><\?[\s\S]*?\?>)" +                    // 处理指令 <?xml ?>
            @"|(?<closetag></)" +                                // 闭合标签开始 </
            @"|(?<opentag><)" +                                  // 开标签开始 <
            @"|(?<tagend>>)" +                                   // 标签结束 >
            @"|(?<selfclose>/>)" +                               // 自闭合 />
            @"|(?<attr>[\w:.\-]+)(?<eq>=)" +                    // 属性名 =
            @"|(?<value>""[^""]*"")" +                           // 属性值 "..."
            @"|(?<value2>'[^']*')",                             // 属性值 '...'
            RegexOptions.Compiled);

        // 跟踪当前是否在标签内部
        bool inTag = false;

        foreach (Match m in regex.Matches(source))
        {
            int idx = m.Index;
            int len = m.Length;

            if (m.Groups["comment"].Success)
            {
                spans.Add(new Span(idx, len, CommentBrush));
            }
            else if (m.Groups["cdata"].Success)
            {
                spans.Add(new Span(idx, len, CommentBrush));
            }
            else if (m.Groups["procinst"].Success)
            {
                spans.Add(new Span(idx, len, XmlDeclBrush));
            }
            else if (m.Groups["closetag"].Success)
            {
                inTag = true;
                spans.Add(new Span(idx, len, BracketBrush));
            }
            else if (m.Groups["opentag"].Success)
            {
                inTag = true;
                spans.Add(new Span(idx, len, BracketBrush));

                // 尝试读取紧接着的标签名
                var afterText = source.Substring(idx + 1);
                var nameMatch = Regex.Match(afterText, @"^([\w:.\-]+)");
                if (nameMatch.Success)
                {
                    spans.Add(new Span(idx + 1, nameMatch.Length, TagBrush));
                }
            }
            else if (m.Groups["tagend"].Success)
            {
                inTag = false;
                spans.Add(new Span(idx, len, BracketBrush));
            }
            else if (m.Groups["selfclose"].Success)
            {
                inTag = false;
                spans.Add(new Span(idx, len, BracketBrush));
            }
            else if (m.Groups["attr"].Success)
            {
                if (inTag)
                    spans.Add(new Span(m.Groups["attr"].Index, m.Groups["attr"].Length, AttrNameBrush));
                if (m.Groups["eq"].Success)
                    spans.Add(new Span(m.Groups["eq"].Index, m.Groups["eq"].Length, BracketBrush));
            }
            else if (m.Groups["value"].Success)
            {
                spans.Add(new Span(idx, len, AttrValueBrush));
            }
            else if (m.Groups["value2"].Success)
            {
                spans.Add(new Span(idx, len, AttrValueBrush));
            }
        }

        spans.Sort((a, b) => a.Start.CompareTo(b.Start));
        return spans;
    }
}
