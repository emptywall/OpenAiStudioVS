using System;
using System.Collections.Generic;
using System.Text;

namespace OpenAiStudioVS.Services
{
    public sealed class MarkdownSegment
    {
        public bool IsCodeBlock { get; set; }
        public string Language { get; set; } = string.Empty;
        public string Content { get; set; } = string.Empty;
    }

    internal static class MarkdownCodeBlockParser
    {
        public static List<MarkdownSegment> Parse(string markdown)
        {
            var result = new List<MarkdownSegment>();
            if (string.IsNullOrEmpty(markdown))
            {
                return result;
            }

            string normalized = markdown.Replace("\r\n", "\n");
            string[] lines = normalized.Split('\n');

            var textBuf = new StringBuilder();
            var codeBuf = new StringBuilder();
            bool inCode = false;
            string currentLang = string.Empty;

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                string trimmed = line.TrimStart();

                if (trimmed.StartsWith("```", StringComparison.Ordinal))
                {
                    if (!inCode)
                    {
                        FlushText(result, textBuf);
                        inCode = true;
                        currentLang = trimmed.Length > 3 ? trimmed.Substring(3).Trim() : string.Empty;
                    }
                    else
                    {
                        result.Add(new MarkdownSegment
                        {
                            IsCodeBlock = true,
                            Language = currentLang,
                            Content = codeBuf.ToString().TrimEnd('\n')
                        });
                        codeBuf.Clear();
                        currentLang = string.Empty;
                        inCode = false;
                    }
                    continue;
                }

                if (inCode)
                {
                    codeBuf.AppendLine(line);
                }
                else
                {
                    textBuf.AppendLine(line);
                }
            }

            if (inCode)
            {
                result.Add(new MarkdownSegment
                {
                    IsCodeBlock = true,
                    Language = currentLang,
                    Content = codeBuf.ToString().TrimEnd('\n')
                });
            }
            else
            {
                FlushText(result, textBuf);
            }

            return result;
        }

        public static string StripOuterCodeFence(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return text ?? string.Empty;
            }

            string trimmed = text.Trim();
            if (!trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                return text;
            }

            int firstNewline = trimmed.IndexOf('\n');
            if (firstNewline < 0)
            {
                return trimmed;
            }

            string body = trimmed.Substring(firstNewline + 1);
            int lastFence = body.LastIndexOf("```", StringComparison.Ordinal);
            if (lastFence >= 0)
            {
                body = body.Substring(0, lastFence);
            }

            return body.TrimEnd('\r', '\n');
        }

        private static void FlushText(List<MarkdownSegment> result, StringBuilder textBuf)
        {
            string s = textBuf.ToString().Trim('\r', '\n');
            if (s.Length > 0)
            {
                result.Add(new MarkdownSegment
                {
                    IsCodeBlock = false,
                    Content = s
                });
            }
            textBuf.Clear();
        }
    }
}
