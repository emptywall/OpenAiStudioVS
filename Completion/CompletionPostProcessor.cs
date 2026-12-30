using System;
using OpenAiStudioVS.Services;

namespace OpenAiStudioVS.Completion
{
    internal static class CompletionPostProcessor
    {
        public static string Clean(
            string raw,
            string lineBeforeCursor,
            string lineAfterCursor,
            string suffix,
            int maxLines,
            string lineBreak)
        {
            if (string.IsNullOrEmpty(raw))
            {
                return null;
            }

            string text = MarkdownCodeBlockParser.StripOuterCodeFence(raw);
            if (string.IsNullOrEmpty(text))
            {
                return null;
            }

            // Normalize line endings internally to \n for clean trimming.
            text = text.Replace("\r\n", "\n").Replace("\r", "\n");

            // Drop leading blank lines if cursor is already mid-line with non-whitespace before it.
            if (!string.IsNullOrWhiteSpace(lineBeforeCursor))
            {
                while (text.StartsWith("\n", StringComparison.Ordinal) && text.Length > 1)
                {
                    text = text.Substring(1);
                }
            }

            // Remove accidental repetition of the current line prefix.
            if (!string.IsNullOrEmpty(lineBeforeCursor))
            {
                if (text.StartsWith(lineBeforeCursor, StringComparison.Ordinal))
                {
                    text = text.Substring(lineBeforeCursor.Length);
                }
                else
                {
                    string trimmedBefore = lineBeforeCursor.TrimStart();
                    if (!string.IsNullOrEmpty(trimmedBefore) && text.StartsWith(trimmedBefore, StringComparison.Ordinal))
                    {
                        text = text.Substring(trimmedBefore.Length);
                    }
                }
            }

            // Remove trailing overlap with existing suffix on the same line.
            if (!string.IsNullOrEmpty(lineAfterCursor) && lineAfterCursor.Trim().Length > 0)
            {
                string trimmedAfter = lineAfterCursor.TrimEnd();
                if (trimmedAfter.Length > 0 && text.EndsWith(trimmedAfter, StringComparison.Ordinal))
                {
                    text = text.Substring(0, text.Length - trimmedAfter.Length);
                }
            }

            // Remove trailing overlap with the start of suffix (up to 64 chars).
            if (!string.IsNullOrEmpty(suffix))
            {
                int maxOverlap = Math.Min(Math.Min(text.Length, suffix.Length), 64);
                string normSuffix = suffix.Substring(0, Math.Min(suffix.Length, 128)).Replace("\r\n", "\n").Replace("\r", "\n");
                for (int len = maxOverlap; len >= 4; len--)
                {
                    if (normSuffix.StartsWith(text.Substring(text.Length - len), StringComparison.Ordinal))
                    {
                        text = text.Substring(0, text.Length - len);
                        break;
                    }
                }
            }

            // Enforce max lines limit.
            int effectiveMax = Math.Max(1, maxLines);
            string[] lines = text.Split('\n');
            if (lines.Length > effectiveMax)
            {
                string[] clipped = new string[effectiveMax];
                Array.Copy(lines, 0, clipped, 0, effectiveMax);
                text = string.Join("\n", clipped);
            }

            // Trim trailing blank whitespace lines while keeping meaningful indentation.
            text = text.TrimEnd('\n', ' ', '\t');
            if (string.IsNullOrEmpty(text))
            {
                return null;
            }

            string targetBreak = string.IsNullOrEmpty(lineBreak) ? "\r\n" : lineBreak;
            if (targetBreak != "\n")
            {
                text = text.Replace("\n", targetBreak);
            }

            return text;
        }
    }
}
