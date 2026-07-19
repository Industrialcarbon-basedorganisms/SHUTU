using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace TiaOpennessWpf.Helpers;

/// <summary>
/// 为 RichTextBox 提供 SCL 语法高亮的附加行为。
/// 用法：&lt;RichTextBox helpers:SclRichTextBoxHelper.HighlightedText="{Binding SclSource}" /&gt;
/// 支持双向绑定：ViewModel → 高亮渲染，用户编辑 → 回写 ViewModel。
/// </summary>
public static class SclRichTextBoxHelper
{
    public static readonly DependencyProperty HighlightedTextProperty =
        DependencyProperty.RegisterAttached(
            "HighlightedText",
            typeof(string),
            typeof(SclRichTextBoxHelper),
            new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnHighlightedTextChanged));

    private static readonly DependencyProperty IsUpdatingProperty =
        DependencyProperty.RegisterAttached(
            "IsUpdating", typeof(bool), typeof(SclRichTextBoxHelper),
            new PropertyMetadata(false));

    public static string GetHighlightedText(DependencyObject d) => (string)d.GetValue(HighlightedTextProperty);
    public static void SetHighlightedText(DependencyObject d, string value) => d.SetValue(HighlightedTextProperty, value);

    // ── 属性变更：ViewModel 更新 → 重绘 RichTextBox ──
    private static void OnHighlightedTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var rtb = d as RichTextBox;
        if (rtb == null) return;
        if (GetIsUpdating(rtb)) return;

        // 首次绑定：挂载事件
        if (!_hooked.Any(w => w.TryGetTarget(out var t) && t == rtb))
        {
            _hooked.Add(new WeakReference<RichTextBox>(rtb));
            rtb.TextChanged += OnRichTextBoxTextChanged;
            rtb.Unloaded += OnRichTextBoxUnloaded;
            rtb.Loaded += OnRichTextBoxLoaded;
        }

        var newText = (string)e.NewValue ?? string.Empty;

        // 避免重复渲染（内容未变）。WPF TextRange.Text 用 \r\n 并可能附尾换行，
        // 而绑定源 newText 常为 \n，故比较前先归一化换行，否则比较永远不等→多余重渲染。
        var current = GetDocumentPlainText(rtb);
        if (NormalizeForCompare(current) == NormalizeForCompare(newText)) return;

        SetIsUpdating(rtb, true);
        try
        {
            var caret = rtb.CaretPosition;
            ApplyHighlighting(rtb, newText);
            // 尝试恢复光标位置
            try { rtb.CaretPosition = caret; } catch { rtb.CaretPosition = rtb.Document.ContentStart; }
        }
        finally { SetIsUpdating(rtb, false); }
    }

    // ── 用户编辑 → 回写 ViewModel + 实时高亮 ──
    private static void OnRichTextBoxTextChanged(object sender, TextChangedEventArgs e)
    {
        var rtb = (RichTextBox)sender;
        if (GetIsUpdating(rtb)) return;

        var text = GetDocumentPlainText(rtb);

        SetIsUpdating(rtb, true);
        try
        {
            // 回写 ViewModel
            rtb.SetCurrentValue(HighlightedTextProperty, text);

            // 实时高亮（保留光标）
            var caret = rtb.CaretPosition;
            ApplyHighlighting(rtb, text);
            try { rtb.CaretPosition = caret; } catch { rtb.CaretPosition = rtb.Document.ContentStart; }
        }
        finally { SetIsUpdating(rtb, false); }
    }

    private static void OnRichTextBoxUnloaded(object sender, RoutedEventArgs e)
    {
        var rtb = (RichTextBox)sender;
        rtb.TextChanged -= OnRichTextBoxTextChanged;
        rtb.Unloaded -= OnRichTextBoxUnloaded;
        rtb.Loaded -= OnRichTextBoxLoaded;
        // 移除弱引用，下次 Loaded / HighlightedTextChanged 会重新挂载
        _hooked.RemoveAll(w => !w.TryGetTarget(out var t) || t == rtb);
    }

    // ── 恢复窗口 / Tab 切换后重新挂载并刷新高亮 ──
    private static void OnRichTextBoxLoaded(object sender, RoutedEventArgs e)
    {
        var rtb = (RichTextBox)sender;
        if (_hooked.Any(w => w.TryGetTarget(out var t) && t == rtb)) return;

        _hooked.Add(new WeakReference<RichTextBox>(rtb));
        rtb.TextChanged += OnRichTextBoxTextChanged;
        rtb.Unloaded += OnRichTextBoxUnloaded;

        // 重新应用高亮（恢复窗口后 RichTextBox 可能丢失内容）
        var text = GetHighlightedText(rtb);
        if (!string.IsNullOrEmpty(text) && GetDocumentPlainText(rtb) != text)
        {
            SetIsUpdating(rtb, true);
            try { ApplyHighlighting(rtb, text); }
            finally { SetIsUpdating(rtb, false); }
        }
    }

    // ── 核心：应用语法高亮 ──
    private static void ApplyHighlighting(RichTextBox rtb, string text)
    {
        var doc = rtb.Document;
        // 清空并用纯文本重建（保留段落结构）
        doc.Blocks.Clear();

        if (string.IsNullOrEmpty(text))
        {
            doc.Blocks.Add(new Paragraph());
            return;
        }

        // 换行拆分
        var lines = text.Split('\n');
        var globalOffset = 0;
        // 分行是为了保留换行符位置的正确性
        var allSpans = SclSyntaxHighlighter.Tokenize(text);

        var paragraph = new Paragraph
        {
            Margin = new Thickness(0),
            LineHeight = 1, // 紧凑行距（与 TextBox 一致）
        };

        for (int lineIdx = 0; lineIdx < lines.Length; lineIdx++)
        {
            var line = lines[lineIdx];
            var lineStart = globalOffset;
            var lineEnd = lineStart + line.Length;

            if (line.Length > 0)
            {
                RenderLine(paragraph, line, lineStart, allSpans);
            }

            if (lineIdx < lines.Length - 1)
                paragraph.Inlines.Add(new LineBreak());

            globalOffset = lineEnd + 1; // +1 for \n
        }

        doc.Blocks.Add(paragraph);
    }

    private static void RenderLine(Paragraph para, string line, int lineOffset, System.Collections.Generic.List<SclSyntaxHighlighter.Span> allSpans)
    {
        // 找出当前行范围内的着色片段
        var lineEnd = lineOffset + line.Length;
        var lineSpans = new System.Collections.Generic.List<(int localStart, int localEnd, Brush brush)>();

        foreach (var s in allSpans)
        {
            if (s.Start >= lineEnd) break;
            if (s.Start + s.Length <= lineOffset) continue;

            var localStart = Math.Max(0, s.Start - lineOffset);
            var localEnd = Math.Min(line.Length, s.Start + s.Length - lineOffset);
            if (localStart < localEnd)
                lineSpans.Add((localStart, localEnd, s.Brush));
        }

        if (lineSpans.Count == 0)
        {
            // 无着色，纯文本
            para.Inlines.Add(new Run(line));
            return;
        }

        // 按位置排序后，交替插入普通文本和着色文本
        lineSpans.Sort((a, b) => a.localStart.CompareTo(b.localStart));

        // 合并重叠/相邻同色 span
        var merged = new System.Collections.Generic.List<(int start, int end, Brush brush)>();
        foreach (var sp in lineSpans)
        {
            if (merged.Count > 0)
            {
                var last = merged[merged.Count - 1];
                if (sp.localStart <= last.end && sp.brush.Equals(last.brush))
                {
                    merged[merged.Count - 1] = (last.start, Math.Max(last.end, sp.localEnd), last.brush);
                    continue;
                }
            }
            merged.Add(sp);
        }

        int pos = 0;
        foreach (var (start, end, brush) in merged)
        {
            if (start > pos)
            {
                // 前导普通文本
                para.Inlines.Add(new Run(line.Substring(pos, start - pos)));
            }
            // 着色文本
            para.Inlines.Add(new Run(line.Substring(start, end - start))
            {
                Foreground = brush,
                FontWeight = FontWeights.Normal,
            });
            pos = end;
        }
        // 尾部剩余文本
        if (pos < line.Length)
            para.Inlines.Add(new Run(line.Substring(pos)));
    }

    // ── 工具方法 ──
    private static string GetDocumentPlainText(RichTextBox rtb)
    {
        var range = new TextRange(rtb.Document.ContentStart, rtb.Document.ContentEnd);
        return range.Text;
    }

    /// <summary>归一化换行并去除尾部换行，供内容相等比较（避免 CRLF/LF 差异导致误判）。</summary>
    private static string NormalizeForCompare(string s)
        => (s ?? string.Empty).Replace("\r\n", "\n").Replace("\r", "\n").TrimEnd('\n');

    private static bool GetIsUpdating(DependencyObject d) => (bool)d.GetValue(IsUpdatingProperty);
    private static void SetIsUpdating(DependencyObject d, bool value) => d.SetValue(IsUpdatingProperty, value);

    // ── WeakReference 列表（避免内存泄漏） ──
    private static readonly System.Collections.Generic.List<WeakReference<RichTextBox>> _hooked = new();



}
