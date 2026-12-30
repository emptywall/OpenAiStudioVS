using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace OpenAiStudioVS.Infrastructure
{
    internal static class MarkdownBlockRenderer
    {
        private static readonly FontFamily BodyFont = new FontFamily("Segoe UI, Microsoft YaHei UI");
        private static readonly FontFamily MonoFont = new FontFamily("Consolas, Cascadia Mono, Courier New");
        private static readonly Brush InlineCodeBg = CreateFrozenBrush(Color.FromArgb(40, 128, 128, 128));
        private static readonly Brush AccentBrush = CreateFrozenBrush(Color.FromRgb(14, 165, 233));
        private static readonly Brush QuoteBorderBrush = CreateFrozenBrush(Color.FromArgb(140, 14, 165, 233));
        private static readonly Brush RuleBrush = CreateFrozenBrush(Color.FromArgb(50, 128, 128, 128));

        public static RichTextBox CreateMarkdownBlock(string markdownText, Brush foreground, MouseWheelEventHandler wheelHandler)
        {
            var doc = new FlowDocument
            {
                PagePadding = new Thickness(0),
                FontFamily = BodyFont,
                FontSize = 12.5,
                LineHeight = 20,
                Foreground = foreground ?? Brushes.White
            };

            string normalized = (markdownText ?? string.Empty).Replace("\r\n", "\n").Replace("\r", "\n");
            string[] lines = normalized.Split('\n');

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                string trimmed = line.Trim();

                if (trimmed.Length == 0)
                {
                    continue;
                }

                // Horizontal rule
                if (IsHorizontalRule(trimmed))
                {
                    var rulePara = new Paragraph
                    {
                        Margin = new Thickness(0, 6, 0, 6),
                        BorderBrush = RuleBrush,
                        BorderThickness = new Thickness(0, 1, 0, 0),
                        FontSize = 1,
                        LineHeight = 1
                    };
                    doc.Blocks.Add(rulePara);
                    continue;
                }

                // Headings
                int headingLevel = GetHeadingLevel(trimmed);
                if (headingLevel > 0)
                {
                    string hText = trimmed.Substring(headingLevel).Trim();
                    double fontSize = headingLevel == 1 ? 16 : (headingLevel == 2 ? 14.5 : (headingLevel == 3 ? 13.5 : 13));
                    var hPara = new Paragraph
                    {
                        Margin = new Thickness(0, headingLevel <= 2 ? 8 : 6, 0, 3),
                        FontSize = fontSize,
                        FontWeight = FontWeights.SemiBold,
                        LineHeight = fontSize + 6
                    };
                    AppendFormattedInlines(hPara.Inlines, hText);
                    doc.Blocks.Add(hPara);
                    continue;
                }

                // Blockquote
                if (trimmed.StartsWith(">", StringComparison.Ordinal))
                {
                    string qText = trimmed.Length > 1 ? trimmed.Substring(1).TrimStart() : string.Empty;
                    var qPara = new Paragraph
                    {
                        Margin = new Thickness(2, 3, 0, 3),
                        Padding = new Thickness(9, 2, 4, 2),
                        BorderBrush = QuoteBorderBrush,
                        BorderThickness = new Thickness(3, 0, 0, 0),
                        FontStyle = FontStyles.Normal
                    };
                    AppendFormattedInlines(qPara.Inlines, qText);
                    doc.Blocks.Add(qPara);
                    continue;
                }

                // Unordered list item
                if (trimmed.StartsWith("- ", StringComparison.Ordinal) ||
                    trimmed.StartsWith("* ", StringComparison.Ordinal) ||
                    trimmed.StartsWith("• ", StringComparison.Ordinal))
                {
                    int leadingSpaces = CountLeadingSpaces(line);
                    double indent = 12 + Math.Min(36, leadingSpaces * 6);
                    string itemText = trimmed.Substring(2).TrimStart();
                    var liPara = new Paragraph
                    {
                        Margin = new Thickness(indent, 1.5, 0, 1.5),
                        TextIndent = -10
                    };
                    liPara.Inlines.Add(new Run("• ") { Foreground = AccentBrush, FontWeight = FontWeights.Bold });
                    AppendFormattedInlines(liPara.Inlines, itemText);
                    doc.Blocks.Add(liPara);
                    continue;
                }

                // Ordered list item
                if (TrySplitOrderedListPrefix(trimmed, out string numberPrefix, out string orderedBody))
                {
                    int leadingSpaces = CountLeadingSpaces(line);
                    double indent = 18 + Math.Min(36, leadingSpaces * 6);
                    var olPara = new Paragraph
                    {
                        Margin = new Thickness(indent, 1.5, 0, 1.5),
                        TextIndent = -16
                    };
                    olPara.Inlines.Add(new Run(numberPrefix + " ") { Foreground = AccentBrush, FontWeight = FontWeights.SemiBold });
                    AppendFormattedInlines(olPara.Inlines, orderedBody);
                    doc.Blocks.Add(olPara);
                    continue;
                }

                // Normal paragraph
                var para = new Paragraph
                {
                    Margin = new Thickness(0, 1.5, 0, 3)
                };
                AppendFormattedInlines(para.Inlines, line);
                doc.Blocks.Add(para);
            }

            if (doc.Blocks.Count == 0)
            {
                doc.Blocks.Add(new Paragraph(new Run(markdownText ?? string.Empty)) { Margin = new Thickness(0) });
            }

            var rtb = new RichTextBox(doc)
            {
                IsReadOnly = true,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Foreground = foreground ?? Brushes.White,
                Padding = new Thickness(0),
                Margin = new Thickness(0),
                IsUndoEnabled = false,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                FocusVisualStyle = null
            };

            if (wheelHandler != null)
            {
                rtb.PreviewMouseWheel += wheelHandler;
            }

            return rtb;
        }

        private static void AppendFormattedInlines(InlineCollection inlines, string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return;
            }

            int i = 0;
            int n = text.Length;
            int plainStart = 0;

            while (i < n)
            {
                // Inline code: `code`
                if (text[i] == '`')
                {
                    int end = text.IndexOf('`', i + 1);
                    if (end > i + 1)
                    {
                        FlushPlain(inlines, text, plainStart, i);
                        string code = text.Substring(i + 1, end - i - 1);
                        var run = new Run(" " + code + " ")
                        {
                            FontFamily = MonoFont,
                            FontSize = 11.5,
                            Background = InlineCodeBg
                        };
                        inlines.Add(run);
                        i = end + 1;
                        plainStart = i;
                        continue;
                    }
                }

                // Bold: **text**
                if (text[i] == '*' && i + 1 < n && text[i + 1] == '*')
                {
                    int end = text.IndexOf("**", i + 2, StringComparison.Ordinal);
                    if (end > i + 2)
                    {
                        FlushPlain(inlines, text, plainStart, i);
                        string boldText = text.Substring(i + 2, end - i - 2);
                        var bold = new Bold();
                        AppendFormattedInlines(bold.Inlines, boldText);
                        inlines.Add(bold);
                        i = end + 2;
                        plainStart = i;
                        continue;
                    }
                }

                // Italic: *text*
                if (text[i] == '*')
                {
                    int end = text.IndexOf('*', i + 1);
                    if (end > i + 1 && (end + 1 >= n || text[end + 1] != '*'))
                    {
                        FlushPlain(inlines, text, plainStart, i);
                        string italicText = text.Substring(i + 1, end - i - 1);
                        inlines.Add(new Italic(new Run(italicText)));
                        i = end + 1;
                        plainStart = i;
                        continue;
                    }
                }

                i++;
            }

            FlushPlain(inlines, text, plainStart, n);
        }

        private static void FlushPlain(InlineCollection inlines, string text, int start, int end)
        {
            if (end > start)
            {
                inlines.Add(new Run(text.Substring(start, end - start)));
            }
        }

        private static int GetHeadingLevel(string trimmed)
        {
            int count = 0;
            while (count < trimmed.Length && count < 6 && trimmed[count] == '#')
            {
                count++;
            }
            if (count > 0 && count < trimmed.Length && trimmed[count] == ' ')
            {
                return count;
            }
            return 0;
        }

        private static bool IsHorizontalRule(string trimmed)
        {
            if (trimmed.Length < 3)
            {
                return false;
            }
            char c = trimmed[0];
            if (c != '-' && c != '*' && c != '_')
            {
                return false;
            }
            for (int i = 0; i < trimmed.Length; i++)
            {
                if (trimmed[i] != c && trimmed[i] != ' ')
                {
                    return false;
                }
            }
            return true;
        }

        private static bool TrySplitOrderedListPrefix(string trimmed, out string prefix, out string body)
        {
            prefix = string.Empty;
            body = string.Empty;
            int i = 0;
            while (i < trimmed.Length && i < 4 && char.IsDigit(trimmed[i]))
            {
                i++;
            }
            if (i > 0 && i + 1 < trimmed.Length && trimmed[i] == '.' && trimmed[i + 1] == ' ')
            {
                prefix = trimmed.Substring(0, i + 1);
                body = trimmed.Substring(i + 2).TrimStart();
                return true;
            }
            return false;
        }

        private static int CountLeadingSpaces(string line)
        {
            int count = 0;
            while (count < line.Length && (line[count] == ' ' || line[count] == '\t'))
            {
                count += line[count] == '\t' ? 2 : 1;
            }
            return count;
        }

        private static SolidColorBrush CreateFrozenBrush(Color color)
        {
            var b = new SolidColorBrush(color);
            b.Freeze();
            return b;
        }
    }
}
