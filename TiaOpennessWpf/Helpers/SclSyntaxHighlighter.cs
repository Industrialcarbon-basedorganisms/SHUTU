using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Windows.Media;

namespace TiaOpennessWpf.Helpers;

/// <summary>
/// SCL (Structured Control Language) 语法高亮解析器。
/// 将 SCL 源码解析为着色片段列表，供 RichTextBox 渲染。
/// </summary>
public static class SclSyntaxHighlighter
{
    // ── 颜色定义（VS Code Dark+ 风格） ──
    public static readonly SolidColorBrush KeywordBrush    = new(Color.FromRgb(0x56, 0x9C, 0xD6)); // 蓝
    public static readonly SolidColorBrush TypeBrush       = new(Color.FromRgb(0x4E, 0xC9, 0xB0)); // 青绿
    public static readonly SolidColorBrush NumberBrush     = new(Color.FromRgb(0xB5, 0xCE, 0xA8)); // 浅绿
    public static readonly SolidColorBrush StringBrush     = new(Color.FromRgb(0xCE, 0x91, 0x78)); // 橙
    public static readonly SolidColorBrush CommentBrush    = new(Color.FromRgb(0x6A, 0x99, 0x55)); // 绿
    public static readonly SolidColorBrush ConstantBrush   = new(Color.FromRgb(0x56, 0x9C, 0xD6)); // 蓝（常量）
    public static readonly SolidColorBrush BuiltinBrush    = new(Color.FromRgb(0xDC, 0xDC, 0xAA)); // 淡黄

    // ── 关键字清单 ──
    private static readonly HashSet<string> Keywords = new()
    {
        // 控制流
        "IF", "THEN", "ELSE", "ELSIF", "END_IF",
        "CASE", "OF", "END_CASE",
        "FOR", "TO", "BY", "DO", "END_FOR",
        "WHILE", "END_WHILE", "REPEAT", "UNTIL", "END_REPEAT",
        "CONTINUE", "EXIT", "RETURN", "GOTO", "JMP",
        // 声明
        "VAR", "VAR_INPUT", "VAR_OUTPUT", "VAR_IN_OUT",
        "VAR_TEMP", "VAR_STAT", "VAR_GLOBAL", "VAR_CONSTANT", "VAR_EXTERNAL", "END_VAR",
        "CONSTANT", "AT", "RETAIN", "NON_RETAIN", "OVERLAP",
        // 块声明
        "TYPE", "END_TYPE", "STRUCT", "END_STRUCT",
        "FUNCTION_BLOCK", "FUNCTION", "ORGANIZATION_BLOCK",
        "DATA_BLOCK", "END_DATA_BLOCK",
        "BEGIN", "END_FUNCTION_BLOCK", "END_FUNCTION", "END_ORGANIZATION_BLOCK",
        "END_REGION", "REGION",
        // 面向对象
        "EXTENDS", "IMPLEMENTS", "OVERRIDE", "ABSTRACT", "FINAL",
        "PROPERTY", "END_PROPERTY", "GET", "SET",
        "METHOD", "END_METHOD",
        // 逻辑
        "AND", "OR", "XOR", "NOT", "MOD", "DIV",
        // 其他
        "ARRAY", "POINTER", "REF_TO", "ENO", "EN",
        "SUPER", "THIS", "NIL",
    };

    private static readonly HashSet<string> Types = new()
    {
        "BOOL", "BYTE", "WORD", "DWORD", "LWORD",
        "SINT", "INT", "DINT", "LINT",
        "USINT", "UINT", "UDINT", "ULINT",
        "REAL", "LREAL", "CHAR", "WCHAR", "STRING", "WSTRING",
        "TIME", "LTIME", "S5TIME",
        "DATE", "TIME_OF_DAY", "TOD", "LTOD", "DATE_AND_TIME", "DT", "DTL", "LDT",
        "LTIME_OF_DAY", "LDATE_AND_TIME",
        "ANY", "VOID", "BLOCK_DB", "BLOCK_FB", "BLOCK_FC",
        "COUNTER", "TIMER",
        "HWANY", "HWIDENTIFICATION", "HWIOSYSTEM", "HWDP", "HWINTERFACE", "HWDIAGNOSTIC",
        "POINTER", "UNICODE_CHAR", "UNICODE_STRING",
    };

    private static readonly HashSet<string> Constants = new()
    {
        "TRUE", "FALSE", "NULL",
    };

    private static readonly HashSet<string> Builtins = new()
    {
        // 选择/比较
        "SEL", "MUX", "MIN", "MAX", "LIMIT",
        // 数学
        "ABS", "SQRT", "SQR", "EXP", "EXPT", "LN", "LOG",
        "SIN", "COS", "TAN", "ASIN", "ACOS", "ATAN",
        "TRUNC", "ROUND", "CEIL", "FLOOR", "FRAC",
        // 字符串
        "LEN", "CONCAT", "LEFT", "RIGHT", "MID",
        "INSERT", "DELETE", "REPLACE", "FIND",
        // 转换
        "INT_TO_STRING", "STRING_TO_INT",
        "REAL_TO_STRING", "STRING_TO_REAL",
        "DINT_TO_STRING", "STRING_TO_DINT",
        "TO_STRING", "TO_INT", "TO_REAL", "TO_DINT",
        "TO_TIME", "TO_DATE", "TO_CHAR", "TO_WCHAR",
        "DT_TO_TOD", "DT_TO_DATE", "DT_TO_DINT",
        "TOD_TO_DINT", "DATE_TO_DINT", "TIME_TO_DINT",
        "DINT_TO_TIME", "DINT_TO_DATE", "DINT_TO_TOD",
        // 比较字符串
        "EQ_STRNG", "GE_STRNG", "GT_STRNG",
        "LE_STRNG", "LT_STRNG", "NE_STRNG",
        // 移动/移位
        "MOVE", "MOVE_BLK", "UMOVE_BLK", "FILL_BLK",
        "SWAP", "SHR", "SHL", "ROR", "ROL",
        // 定时器/计数器/触发器
        "R_TRIG", "F_TRIG", "CTU", "CTD", "CTUD",
        "TON", "TOF", "TP", "SR", "RS",
        // 模拟量
        "SCALE_X", "NORM_X",
        // 错误
        "GET_ERROR", "GET_ERR_ID",
    };

    // SCL 词法扫描正则（提为 static readonly + Compiled，避免每次 Tokenize 重复编译）。
    // 匹配：字符串、注释、数字、标识符（一次扫描，按优先级处理）
    private static readonly Regex TokenRegex = new(
        @"('(?:[^'\\]|\\.)*')" +           // 1: 字符串 '...'
        @"|(//[^\n]*)" +                     // 2: 行注释 //
        @"|(\(\*[\s\S]*?\*\))" +             // 3: 块注释 (* ... *)
        @"|(\b\d+(?:\.\d+)?(?:[eE][+-]?\d+)?\b)" + // 4: 数字
        @"|(?:#)?(\b[a-zA-Z_]\w*\b)" +       // 5: 标识符（含 # 前缀的 DB 引用如 "DB1".Var）
        @"|(#\w+)" +                          // 6: # 前缀标识符
        @"|([<>]=?|:=|[+\-*/=<>])",           // 7: 运算符（可选，后续可扩展）
        RegexOptions.Multiline | RegexOptions.Compiled);

    /// <summary>着色片段</summary>
    public readonly struct Span(int start, int length, Brush brush)
    {
        public int Start { get; } = start;
        public int Length { get; } = length;
        public Brush Brush { get; } = brush;
    }

    /// <summary>解析 SCL 源码，返回着色片段列表</summary>
    public static List<Span> Tokenize(string source)
    {
        var spans = new List<Span>();
        if (string.IsNullOrEmpty(source)) return spans;

        // 先收集注释/字符串的位置（它们内部不做关键字着色）
        var noHighlight = new List<(int start, int end)>();
        foreach (Match m in TokenRegex.Matches(source))
        {
            if (m.Groups[1].Success) { spans.Add(new Span(m.Index, m.Length, StringBrush));   noHighlight.Add((m.Index, m.Index + m.Length)); }
            else if (m.Groups[2].Success) { spans.Add(new Span(m.Index, m.Length, CommentBrush)); noHighlight.Add((m.Index, m.Index + m.Length)); }
            else if (m.Groups[3].Success) { spans.Add(new Span(m.Index, m.Length, CommentBrush)); noHighlight.Add((m.Index, m.Index + m.Length)); }
            else if (m.Groups[4].Success) { spans.Add(new Span(m.Index, m.Length, NumberBrush));  noHighlight.Add((m.Index, m.Index + m.Length)); }
            else if (m.Groups[5].Success)
            {
                var word = m.Groups[5].Value.ToUpperInvariant();
                var idx = m.Groups[5].Index;
                var len = m.Groups[5].Length;

                // 检查是否在注释/字符串内
                if (IsInsideNoHighlight(noHighlight, idx))
                    continue;

                if (Constants.Contains(word))
                    spans.Add(new Span(idx, len, ConstantBrush));
                else if (Keywords.Contains(word))
                    spans.Add(new Span(idx, len, KeywordBrush));
                else if (Types.Contains(word))
                    spans.Add(new Span(idx, len, TypeBrush));
                else if (Builtins.Contains(word))
                    spans.Add(new Span(idx, len, BuiltinBrush));
            }
            // else if (m.Groups[7].Success) { spans.Add(new Span(m.Index, m.Length, OperatorBrush)); }
        }

        // 按位置排序
        spans.Sort((a, b) => a.Start.CompareTo(b.Start));
        return spans;
    }

    private static bool IsInsideNoHighlight(List<(int start, int end)> regions, int pos)
    {
        foreach (var (s, e) in regions)
            if (pos >= s && pos < e) return true;
        return false;
    }
}
