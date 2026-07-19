using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace TiaOpennessWpf.Helpers;

/// <summary>
/// 为 RichTextBox 提供 XML 语法高亮的附加行为（只读模式）。
/// 用法：&lt;RichTextBox helpers:XmlRichTextBoxHelper.HighlightedText="{Binding BlockXml}" /&gt;
/// </summary>
public static class XmlRichTextBoxHelper
{
    public static readonly DependencyProperty HighlightedTextProperty =
        DependencyProperty.RegisterAttached(
            "HighlightedText",
            typeof(string),
            typeof(XmlRichTextBoxHelper),
            new FrameworkPropertyMetadata(string.Empty, OnHighlightedTextChanged));

    public static string GetHighlightedText(DependencyObject d) => (string)d.GetValue(HighlightedTextProperty);
    public static void SetHighlightedText(DependencyObject d, string value) => d.SetValue(HighlightedTextProperty, value);

    private static void OnHighlightedTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not RichTextBox rtb) return;

        var newText = (string)e.NewValue ?? string.Empty;

        // 避免重复渲染
        var current = GetDocumentPlainText(rtb);
        if (current == newText) return;

        ApplyHighlighting(rtb, newText);
    }

    private static void ApplyHighlighting(RichTextBox rtb, string text)
    {
        var doc = rtb.Document;
        doc.Blocks.Clear();

        if (string.IsNullOrEmpty(text))
        {
            doc.Blocks.Add(new Paragraph());
            return;
        }

        var allSpans = XmlSyntaxHighlighter.Tokenize(text);

        var paragraph = new Paragraph
        {
            Margin = new Thickness(0),
            LineHeight = 1,
        };

        var lines = text.Split('\n');
        int globalOffset = 0;

        for (int lineIdx = 0; lineIdx < lines.Length; lineIdx++)
        {
            var line = lines[lineIdx];
            if (line.Length > 0)
                RenderLine(paragraph, line, globalOffset, allSpans);

            if (lineIdx < lines.Length - 1)
                paragraph.Inlines.Add(new LineBreak());

            globalOffset += line.Length + 1; // +1 for \n
        }

        doc.Blocks.Add(paragraph);
    }

    private static void RenderLine(Paragraph para, string line, int lineOffset, List<XmlSyntaxHighlighter.Span> allSpans)
    {
        var lineEnd = lineOffset + line.Length;
        var lineSpans = new List<(int localStart, int localEnd, Brush brush)>();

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
            para.Inlines.Add(new Run(line));
            return;
        }

        lineSpans.Sort((a, b) => a.localStart.CompareTo(b.localStart));

        // 合并相邻同色
        var merged = new List<(int start, int end, Brush brush)>();
        foreach (var sp in lineSpans)
        {
            if (merged.Count > 0)
            {
                var last = merged[^1];
                if (sp.localStart <= last.end && sp.brush.Equals(last.brush))
                {
                    merged[^1] = (last.start, Math.Max(last.end, sp.localEnd), last.brush);
                    continue;
                }
            }
            merged.Add(sp);
        }

        int pos = 0;
        foreach (var (start, end, brush) in merged)
        {
            if (start > pos)
                para.Inlines.Add(new Run(line.Substring(pos, start - pos)));
            para.Inlines.Add(new Run(line.Substring(start, end - start))
            {
                Foreground = brush,
            });
            pos = end;
        }
        if (pos < line.Length)
            para.Inlines.Add(new Run(line.Substring(pos)));
    }

    private static string GetDocumentPlainText(RichTextBox rtb)
    {
        var range = new TextRange(rtb.Document.ContentStart, rtb.Document.ContentEnd);
        return range.Text;
    }
}
