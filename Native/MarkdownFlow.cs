using System;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace Zhaoyue;

static class MarkdownFlow
{
    static readonly Brush Ink = new SolidColorBrush(Color.FromRgb(56, 38, 71));
    static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(104, 65, 139));
    static readonly Brush CodeBg = new SolidColorBrush(Color.FromRgb(244, 236, 251));
    static readonly Brush QuoteBg = new SolidColorBrush(Color.FromRgb(249, 245, 253));
    static readonly Brush BorderTint = new SolidColorBrush(Color.FromRgb(222, 208, 234));
    static readonly FontFamily BodyFont = new("Microsoft YaHei UI");
    static readonly FontFamily MonoFont = new("Consolas");

    static readonly Regex HeadingRegex = new(@"^(#{1,4})\s+(.+)$", RegexOptions.Compiled);
    static readonly Regex BulletRegex = new(@"^\s*[-*•]\s+(.+)$", RegexOptions.Compiled);
    static readonly Regex NumberedRegex = new(@"^\s*(\d+)[\.\)]\s+(.+)$", RegexOptions.Compiled);
    static readonly Regex InlineRegex = new(
        @"(`[^`]+`|\*\*[^*\n]+\*\*|__[^_\n]+__|\*[^*\n]+\*|\[([^\]]+)\]\(([^)\s]+)\))",
        RegexOptions.Compiled);

    internal static FlowDocument CreateDocument() => new()
    {
        FontFamily = BodyFont,
        FontSize = 13.5,
        Foreground = Ink,
        PagePadding = new Thickness(2),
        TextAlignment = TextAlignment.Left
    };

    internal static void AppendTurn(FlowDocument doc, string role, string? markdown, bool isUser = false, bool isNotice = false)
    {
        if (string.IsNullOrWhiteSpace(markdown)) return;
        if (doc.Blocks.Count > 0)
        {
            doc.Blocks.Add(new Paragraph
            {
                BorderBrush = BorderTint,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Margin = new Thickness(0, 4, 0, 6),
                FontSize = 1
            });
        }
        var header = new Paragraph
        {
            Margin = new Thickness(0, 0, 0, 3),
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = isUser ? Ink : isNotice ? new SolidColorBrush(Color.FromRgb(138, 108, 160)) : Accent
        };
        header.Inlines.Add(new Run(role));
        doc.Blocks.Add(header);

        if (isUser || isNotice)
        {
            var p = new Paragraph
            {
                Margin = new Thickness(0, 0, 0, 4),
                LineHeight = 20,
                Background = isUser ? QuoteBg : Brushes.Transparent,
                Padding = isUser ? new Thickness(8, 5, 8, 5) : new Thickness(0)
            };
            p.Inlines.Add(new Run(markdown));
            doc.Blocks.Add(p);
            return;
        }

        AppendMarkdownBlocks(doc, markdown);
    }

    internal static FlowDocument Render(string? markdown)
    {
        var doc = CreateDocument();
        if (string.IsNullOrWhiteSpace(markdown)) return doc;
        AppendMarkdownBlocks(doc, markdown);
        return doc;
    }

    static void AppendMarkdownBlocks(FlowDocument doc, string markdown)
    {

        string[] lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        bool inCode = false;
        var codeLines = new System.Collections.Generic.List<string>();

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            string trimmed = line.Trim();

            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                if (!inCode)
                {
                    inCode = true;
                    codeLines.Clear();
                }
                else
                {
                    inCode = false;
                    AddCodeBlock(doc, string.Join("\n", codeLines));
                    codeLines.Clear();
                }
                continue;
            }

            if (inCode)
            {
                codeLines.Add(line);
                continue;
            }

            if (trimmed.Length == 0) continue;

            if (trimmed is "---" or "***" or "___")
            {
                doc.Blocks.Add(new Paragraph
                {
                    BorderBrush = BorderTint,
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    Margin = new Thickness(0, 4, 0, 8),
                    FontSize = 1
                });
                continue;
            }

            var heading = HeadingRegex.Match(trimmed);
            if (heading.Success)
            {
                int level = heading.Groups[1].Value.Length;
                var p = new Paragraph
                {
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Accent,
                    FontSize = level switch { 1 => 17, 2 => 15.5, 3 => 14.5, _ => 13.5 },
                    Margin = new Thickness(0, doc.Blocks.Count == 0 ? 0 : 8, 0, 4),
                    LineHeight = 22
                };
                AppendInlines(p.Inlines, heading.Groups[2].Value.Trim());
                doc.Blocks.Add(p);
                continue;
            }

            if (trimmed.StartsWith('>'))
            {
                var p = new Paragraph
                {
                    Background = QuoteBg,
                    BorderBrush = Accent,
                    BorderThickness = new Thickness(3, 0, 0, 0),
                    Padding = new Thickness(8, 4, 8, 4),
                    Margin = new Thickness(0, 3, 0, 5),
                    LineHeight = 21
                };
                AppendInlines(p.Inlines, trimmed[1..].Trim());
                doc.Blocks.Add(p);
                continue;
            }

            var bullet = BulletRegex.Match(line);
            if (bullet.Success)
            {
                var p = new Paragraph
                {
                    Margin = new Thickness(12, 1, 0, 3),
                    TextIndent = -10,
                    LineHeight = 21
                };
                p.Inlines.Add(new Run("• ") { Foreground = Accent, FontWeight = FontWeights.Bold });
                AppendInlines(p.Inlines, bullet.Groups[1].Value);
                doc.Blocks.Add(p);
                continue;
            }

            var numbered = NumberedRegex.Match(line);
            if (numbered.Success)
            {
                var p = new Paragraph
                {
                    Margin = new Thickness(16, 1, 0, 3),
                    TextIndent = -16,
                    LineHeight = 21
                };
                p.Inlines.Add(new Run(numbered.Groups[1].Value + ". ") { Foreground = Accent, FontWeight = FontWeights.SemiBold });
                AppendInlines(p.Inlines, numbered.Groups[2].Value);
                doc.Blocks.Add(p);
                continue;
            }

            var para = new Paragraph
            {
                Margin = new Thickness(0, 2, 0, 6),
                LineHeight = 22
            };
            AppendInlines(para.Inlines, line);
            doc.Blocks.Add(para);
        }

        if (inCode && codeLines.Count > 0) AddCodeBlock(doc, string.Join("\n", codeLines));
    }

    static void AddCodeBlock(FlowDocument doc, string code)
    {
        var p = new Paragraph(new Run(code))
        {
            FontFamily = MonoFont,
            FontSize = 12.5,
            Background = CodeBg,
            BorderBrush = BorderTint,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(0, 4, 0, 6),
            LineHeight = 19
        };
        doc.Blocks.Add(p);
    }

    static void AppendInlines(InlineCollection target, string text)
    {
        int pos = 0;
        foreach (Match m in InlineRegex.Matches(text))
        {
            if (m.Index > pos) target.Add(new Run(text[pos..m.Index]));
            string token = m.Value;
            if (token.StartsWith('`') && token.EndsWith('`') && token.Length >= 2)
            {
                target.Add(new Run(" " + token[1..^1] + " ")
                {
                    FontFamily = MonoFont,
                    FontSize = 12.5,
                    Background = CodeBg
                });
            }
            else if ((token.StartsWith("**") && token.EndsWith("**")) || (token.StartsWith("__") && token.EndsWith("__")))
            {
                target.Add(new Bold(new Run(token[2..^2])));
            }
            else if (token.StartsWith('*') && token.EndsWith('*') && token.Length >= 2)
            {
                target.Add(new Italic(new Run(token[1..^1])));
            }
            else if (token.StartsWith('[') && m.Groups[2].Success)
            {
                target.Add(new Run(m.Groups[2].Value) { Foreground = Accent, TextDecorations = TextDecorations.Underline });
            }
            else
            {
                target.Add(new Run(token));
            }
            pos = m.Index + m.Length;
        }
        if (pos < text.Length) target.Add(new Run(text[pos..]));
    }
}
