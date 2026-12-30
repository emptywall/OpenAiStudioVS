using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace OpenAiStudioVS.Services
{
    public enum SuggestionKind
    {
        SlashCommand = 0,
        ContextMention = 1,
        FileMention = 2
    }

    public sealed class PromptSuggestionItem
    {
        public SuggestionKind Kind { get; set; }
        public string InsertText { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public bool ExecuteImmediately { get; set; }

        public override string ToString()
        {
            return string.IsNullOrWhiteSpace(Description)
                ? Title
                : (Title + "   —   " + Description);
        }
    }

    internal static class SlashCommandRegistry
    {
        private static readonly Regex FileMentionRegex = new Regex(@"@file:([^\s]+)", RegexOptions.Compiled);

        private sealed class SlashDef
        {
            public string Command;
            public string InsertText;
            public string Description;
            public bool ExecuteImmediately;
            public string[] Aliases;
        }

        private static readonly SlashDef[] SlashCommands = new[]
        {
            new SlashDef { Command = "/new", InsertText = "/new", Description = "新建对话会话", ExecuteImmediately = true, Aliases = new[] { "new", "新建" } },
            new SlashDef { Command = "/clear", InsertText = "/clear", Description = "清空当前会话消息", ExecuteImmediately = true, Aliases = new[] { "cls", "clear", "清空" } },
            new SlashDef { Command = "/history", InsertText = "/history", Description = "展开/收起历史会话列表", ExecuteImmediately = true, Aliases = new[] { "sessions", "历史" } },
            new SlashDef { Command = "/mode chat", InsertText = "/mode chat", Description = "切换到对话模式 (Chat)", ExecuteImmediately = true, Aliases = new[] { "chat", "对话" } },
            new SlashDef { Command = "/mode agent", InsertText = "/mode agent", Description = "切换到智能体模式 (Agent 工具调用)", ExecuteImmediately = true, Aliases = new[] { "agent", "智能体" } },
            new SlashDef { Command = "/settings", InsertText = "/settings", Description = "打开模型与网关设置窗口", ExecuteImmediately = true, Aliases = new[] { "config", "设置" } },
            new SlashDef { Command = "/model", InsertText = "/model ", Description = "查看或切换模型配置（例：/model deepseek）", ExecuteImmediately = false, Aliases = new[] { "models", "模型" } },
            new SlashDef { Command = "/edit", InsertText = "/edit", Description = "打开选中代码内联修改窗口", ExecuteImmediately = true, Aliases = new[] { "inline", "修改" } },
            new SlashDef { Command = "/complete", InsertText = "/complete", Description = "在当前编辑器手动触发补全", ExecuteImmediately = true, Aliases = new[] { "fim", "补全" } },
            new SlashDef { Command = "/help", InsertText = "/help", Description = "显示所有 / 指令与 @ 上下文帮助", ExecuteImmediately = true, Aliases = new[] { "help", "?", "帮助" } },
            new SlashDef { Command = "/explain", InsertText = "/explain ", Description = "详细解释当前文件或选中代码", ExecuteImmediately = false, Aliases = new[] { "解释" } },
            new SlashDef { Command = "/fix", InsertText = "/fix ", Description = "定位并修复当前代码中的 Bug 或异常", ExecuteImmediately = false, Aliases = new[] { "修复", "bug" } },
            new SlashDef { Command = "/refactor", InsertText = "/refactor ", Description = "重构优化当前代码的可读性与性能", ExecuteImmediately = false, Aliases = new[] { "重构" } },
            new SlashDef { Command = "/tests", InsertText = "/tests ", Description = "为当前代码生成单元测试", ExecuteImmediately = false, Aliases = new[] { "test", "单测", "测试" } },
            new SlashDef { Command = "/doc", InsertText = "/doc ", Description = "为当前代码补充中文 XML 注释/文档", ExecuteImmediately = false, Aliases = new[] { "comment", "注释", "文档" } },
            new SlashDef { Command = "/review", InsertText = "/review ", Description = "对当前代码进行专业 Code Review", ExecuteImmediately = false, Aliases = new[] { "审查" } }
        };

        private static readonly PromptSuggestionItem[] BuiltInMentions = new[]
        {
            new PromptSuggestionItem { Kind = SuggestionKind.ContextMention, Title = "@file", InsertText = "@file ", Description = "强制附带当前打开文件的完整内容" },
            new PromptSuggestionItem { Kind = SuggestionKind.ContextMention, Title = "@selection", InsertText = "@selection ", Description = "强制附带当前编辑器选中的代码" },
            new PromptSuggestionItem { Kind = SuggestionKind.ContextMention, Title = "@workspace", InsertText = "@workspace ", Description = "附带当前解决方案文件目录结构" }
        };

        public static List<PromptSuggestionItem> MatchSlashCommands(string prefix)
        {
            string query = (prefix ?? string.Empty).Trim();
            if (query.StartsWith("/", StringComparison.Ordinal))
            {
                query = query.Substring(1);
            }

            var results = new List<PromptSuggestionItem>();
            for (int i = 0; i < SlashCommands.Length; i++)
            {
                SlashDef def = SlashCommands[i];
                if (MatchesSlash(def, query))
                {
                    results.Add(new PromptSuggestionItem
                    {
                        Kind = SuggestionKind.SlashCommand,
                        Title = def.Command,
                        InsertText = def.InsertText,
                        Description = def.Description,
                        ExecuteImmediately = def.ExecuteImmediately
                    });
                }
            }

            return results;
        }

        public static List<PromptSuggestionItem> MatchMentions(string tokenAfterAt, IList<string> solutionFiles)
        {
            string query = (tokenAfterAt ?? string.Empty).Trim();
            var results = new List<PromptSuggestionItem>();

            for (int i = 0; i < BuiltInMentions.Length; i++)
            {
                PromptSuggestionItem item = BuiltInMentions[i];
                string bare = item.Title.Substring(1);
                if (query.Length == 0 ||
                    bare.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    item.Description.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    results.Add(item);
                }
            }

            if (solutionFiles != null && solutionFiles.Count > 0)
            {
                string fileQuery = query;
                if (fileQuery.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
                {
                    fileQuery = fileQuery.Substring(5);
                }

                int added = 0;
                for (int i = 0; i < solutionFiles.Count && added < 18; i++)
                {
                    string rel = solutionFiles[i];
                    if (string.IsNullOrEmpty(rel))
                    {
                        continue;
                    }

                    string normalized = rel.Replace('\\', '/');
                    if (fileQuery.Length == 0 || normalized.IndexOf(fileQuery, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        results.Add(new PromptSuggestionItem
                        {
                            Kind = SuggestionKind.FileMention,
                            Title = "@file:" + normalized,
                            InsertText = "@file:" + normalized + " ",
                            Description = "引用工作区文件",
                            ExecuteImmediately = false
                        });
                        added++;
                    }
                }
            }

            return results;
        }

        public static bool TryExpandPromptCommand(string rawInput, out string expandedPrompt, out bool forceIncludeContext)
        {
            expandedPrompt = rawInput ?? string.Empty;
            forceIncludeContext = false;

            string trimmed = (rawInput ?? string.Empty).Trim();
            if (!trimmed.StartsWith("/", StringComparison.Ordinal))
            {
                return false;
            }

            string cmd;
            string extra;
            int spaceIdx = trimmed.IndexOf(' ');
            if (spaceIdx >= 0)
            {
                cmd = trimmed.Substring(0, spaceIdx).ToLowerInvariant();
                extra = trimmed.Substring(spaceIdx + 1).Trim();
            }
            else
            {
                cmd = trimmed.ToLowerInvariant();
                extra = string.Empty;
            }

            string baseInstruction;
            switch (cmd)
            {
                case "/explain":
                    baseInstruction = "请用简体中文详细解释以下代码的核心逻辑、关键步骤、边界条件及潜在风险。";
                    break;
                case "/fix":
                    baseInstruction = "请分析以下代码中可能存在的 Bug、空引用、异常或逻辑问题，并给出可直接替换的修复方案与说明。";
                    break;
                case "/refactor":
                    baseInstruction = "请重构以下代码以提升可读性、可维护性和性能，保持原有外部行为不变，并给出重构要点说明。";
                    break;
                case "/tests":
                    baseInstruction = "请为以下代码编写完整、可编译的单元测试，覆盖正常路径、边界情况和异常场景。";
                    break;
                case "/doc":
                    baseInstruction = "请为以下代码补充规范的中文文档注释（如 C# XML 注释）及必要的关键逻辑行内注释。";
                    break;
                case "/review":
                    baseInstruction = "请对以下代码进行严格 Code Review，按严重程度列出问题（正确性、并发/线程安全、性能、安全性、代码风格）并给出改进代码。";
                    break;
                default:
                    return false;
            }

            expandedPrompt = string.IsNullOrEmpty(extra)
                ? baseInstruction
                : (baseInstruction + "\n\n补充要求：" + extra);
            forceIncludeContext = true;
            return true;
        }

        public static List<string> ExtractMentionedFilePaths(string text)
        {
            var result = new List<string>();
            if (string.IsNullOrEmpty(text))
            {
                return result;
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match match in FileMentionRegex.Matches(text))
            {
                string path = match.Groups[1].Value.Trim().TrimEnd(',', ';', ')', ']', '。', '，');
                if (path.Length > 0 && seen.Add(path))
                {
                    result.Add(path);
                }
            }

            return result;
        }

        public static string BuildHelpMarkdown()
        {
            var sb = new StringBuilder();
            sb.AppendLine("可用 `/` 斜杠指令：");
            for (int i = 0; i < SlashCommands.Length; i++)
            {
                sb.AppendLine("• `" + SlashCommands[i].Command + "` — " + SlashCommands[i].Description);
            }
            sb.AppendLine();
            sb.AppendLine("可用 `@` 上下文引用：");
            sb.AppendLine("• `@file` — 强制附带当前打开文件的完整内容");
            sb.AppendLine("• `@selection` — 强制附带当前编辑器选中的代码");
            sb.AppendLine("• `@workspace` — 附带解决方案目录结构");
            sb.AppendLine("• `@file:<相对路径>` — 读取并附带指定工作区文件（输入 `@` 自动模糊匹配）");
            return sb.ToString().TrimEnd();
        }

        private static bool MatchesSlash(SlashDef def, string query)
        {
            if (string.IsNullOrEmpty(query))
            {
                return true;
            }

            string bareCmd = def.Command.Substring(1);
            if (bareCmd.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
            if (def.Description.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
            if (def.Aliases != null)
            {
                for (int i = 0; i < def.Aliases.Length; i++)
                {
                    if (def.Aliases[i].IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return true;
                    }
                }
            }
            return false;
        }
    }
}
