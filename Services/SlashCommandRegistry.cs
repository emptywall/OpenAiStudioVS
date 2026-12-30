using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using OpenAiStudioVS.Settings;

namespace OpenAiStudioVS.Services
{
    public enum SuggestionKind
    {
        SlashCommand = 0,
        ContextMention = 1,
        FileMention = 2,
        DirectoryMention = 3
    }

    public sealed class PromptSuggestionItem
    {
        public SuggestionKind Kind { get; set; }
        public string InsertText { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public bool ExecuteImmediately { get; set; }
        public bool KeepPopupOpen { get; set; }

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
            new SlashDef { Command = "/export", InsertText = "/export", Description = "导出当前会话为 Markdown (.md)", ExecuteImmediately = true, Aliases = new[] { "md", "导出" } },
            new SlashDef { Command = "/copy", InsertText = "/copy", Description = "复制当前会话全文（Markdown）到剪贴板", ExecuteImmediately = true, Aliases = new[] { "copy", "复制" } },
            new SlashDef { Command = "/mode chat", InsertText = "/mode chat", Description = "切换到对话模式 (Chat)", ExecuteImmediately = true, Aliases = new[] { "chat", "对话" } },
            new SlashDef { Command = "/mode agent", InsertText = "/mode agent", Description = "切换到智能体模式 (Agent 工具调用)", ExecuteImmediately = true, Aliases = new[] { "agent", "智能体" } },
            new SlashDef { Command = "/settings", InsertText = "/settings", Description = "打开模型与网关设置窗口", ExecuteImmediately = true, Aliases = new[] { "config", "设置" } },
            new SlashDef { Command = "/shortcuts", InsertText = "/shortcuts", Description = "查看快捷键配置（/shortcuts edit 直达编辑）", ExecuteImmediately = true, Aliases = new[] { "key", "keys", "快捷键" } },
            new SlashDef { Command = "/rules", InsertText = "/rules", Description = "查看当前已加载的项目规则文件与系统提示词", ExecuteImmediately = true, Aliases = new[] { "rule", "规则" } },
            new SlashDef { Command = "/model", InsertText = "/model ", Description = "查看或切换模型配置（例：/model deepseek）", ExecuteImmediately = false, Aliases = new[] { "models", "模型" } },
            new SlashDef { Command = "/edit", InsertText = "/edit", Description = "打开选中代码内联修改窗口", ExecuteImmediately = true, Aliases = new[] { "inline", "修改" } },
            new SlashDef { Command = "/complete", InsertText = "/complete", Description = "在当前编辑器手动触发补全", ExecuteImmediately = true, Aliases = new[] { "fim", "补全" } },
            new SlashDef { Command = "/help", InsertText = "/help", Description = "显示所有 / 指令、自定义模板与 @ 上下文帮助", ExecuteImmediately = true, Aliases = new[] { "help", "?", "帮助" } },
            new SlashDef { Command = "/explain", InsertText = "/explain ", Description = "详细解释当前文件或选中代码", ExecuteImmediately = false, Aliases = new[] { "解释" } },
            new SlashDef { Command = "/fix", InsertText = "/fix ", Description = "定位并修复当前代码中的 Bug 或异常", ExecuteImmediately = false, Aliases = new[] { "修复", "bug" } },
            new SlashDef { Command = "/fix-errors", InsertText = "/fix-errors ", Description = "读取 VS 错误列表并分析修复编译错误", ExecuteImmediately = false, Aliases = new[] { "errors", "报错", "编译" } },
            new SlashDef { Command = "/commit", InsertText = "/commit ", Description = "根据当前 Git 变更生成规范的 Commit Message", ExecuteImmediately = false, Aliases = new[] { "git", "提交" } },
            new SlashDef { Command = "/refactor", InsertText = "/refactor ", Description = "重构优化当前代码的可读性与性能", ExecuteImmediately = false, Aliases = new[] { "重构" } },
            new SlashDef { Command = "/tests", InsertText = "/tests ", Description = "为当前代码生成单元测试", ExecuteImmediately = false, Aliases = new[] { "test", "单测", "测试" } },
            new SlashDef { Command = "/doc", InsertText = "/doc ", Description = "为当前代码补充中文 XML 注释/文档", ExecuteImmediately = false, Aliases = new[] { "comment", "注释", "文档" } },
            new SlashDef { Command = "/review", InsertText = "/review ", Description = "对当前代码进行专业 Code Review", ExecuteImmediately = false, Aliases = new[] { "审查" } }
        };

        private static readonly PromptSuggestionItem[] BuiltInMentions = new[]
        {
            new PromptSuggestionItem { Kind = SuggestionKind.ContextMention, Title = "@file:", InsertText = "@file:", KeepPopupOpen = true, Description = "浏览并引用工作区目录或文件" },
            new PromptSuggestionItem { Kind = SuggestionKind.ContextMention, Title = "@current", InsertText = "@current ", Description = "强制附带当前打开文件的完整内容" },
            new PromptSuggestionItem { Kind = SuggestionKind.ContextMention, Title = "@selection", InsertText = "@selection ", Description = "强制附带当前编辑器选中的代码" },
            new PromptSuggestionItem { Kind = SuggestionKind.ContextMention, Title = "@workspace", InsertText = "@workspace ", Description = "附带当前解决方案文件目录结构" },
            new PromptSuggestionItem { Kind = SuggestionKind.ContextMention, Title = "@errors", InsertText = "@errors ", Description = "附带当前 Visual Studio 错误列表中的编译错误与警告" },
            new PromptSuggestionItem { Kind = SuggestionKind.ContextMention, Title = "@git", InsertText = "@git ", Description = "附带当前仓库的 git status 与 git diff 变更" }
        };

        public static List<PromptSuggestionItem> MatchSlashCommands(string prefix, IList<CustomSlashCommand> customCommands = null)
        {
            string query = (prefix ?? string.Empty).Trim();
            if (query.StartsWith("/", StringComparison.Ordinal))
            {
                query = query.Substring(1);
            }

            var results = new List<PromptSuggestionItem>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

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
                seen.Add(def.Command);
            }

            if (customCommands != null)
            {
                for (int i = 0; i < customCommands.Count; i++)
                {
                    CustomSlashCommand cmd = customCommands[i];
                    if (cmd == null)
                    {
                        continue;
                    }

                    string normalized = CustomSlashCommand.NormalizeCommandName(cmd.Command);
                    if (string.IsNullOrEmpty(normalized) || seen.Contains(normalized))
                    {
                        continue;
                    }

                    string bare = normalized.Substring(1);
                    string desc = cmd.Description ?? string.Empty;
                    if (string.IsNullOrEmpty(query) ||
                        bare.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                        desc.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        results.Add(new PromptSuggestionItem
                        {
                            Kind = SuggestionKind.SlashCommand,
                            Title = normalized,
                            InsertText = normalized + " ",
                            Description = string.IsNullOrEmpty(desc) ? "[自定义指令]" : ("[自定义] " + desc),
                            ExecuteImmediately = false
                        });
                        seen.Add(normalized);
                    }
                }
            }

            return results;
        }

        public static List<PromptSuggestionItem> MatchMentions(
            string tokenAfterAt,
            IList<string> solutionDirs,
            IList<string> solutionFiles,
            bool isLoadingFiles)
        {
            string raw = tokenAfterAt ?? string.Empty;
            string query = raw.Trim();
            var results = new List<PromptSuggestionItem>();

            bool isBareFile = string.Equals(query, "file", StringComparison.OrdinalIgnoreCase);
            bool isFileColon = raw.StartsWith("file:", StringComparison.OrdinalIgnoreCase);
            bool isFileSpace = raw.StartsWith("file ", StringComparison.OrdinalIgnoreCase);
            bool isFileBrowse = isBareFile || isFileColon || isFileSpace;

            int dirCount = solutionDirs == null ? 0 : solutionDirs.Count;
            int fileCount = solutionFiles == null ? 0 : solutionFiles.Count;

            if (isFileBrowse)
            {
                string fileQuery = isBareFile ? string.Empty : raw.Substring(5).Replace('\\', '/');
                if (isFileSpace)
                {
                    fileQuery = fileQuery.TrimStart();
                }

                if (dirCount == 0 && fileCount == 0)
                {
                    if (isLoadingFiles)
                    {
                        results.Add(new PromptSuggestionItem
                        {
                            Kind = SuggestionKind.ContextMention,
                            Title = "@file:",
                            InsertText = "@file:",
                            KeepPopupOpen = true,
                            Description = "正在扫描工作区目录与文件..."
                        });
                    }
                    else
                    {
                        results.Add(new PromptSuggestionItem
                        {
                            Kind = SuggestionKind.ContextMention,
                            Title = "@current",
                            InsertText = "@current ",
                            Description = "当前未检测到工作区文件，可附带当前打开文件"
                        });
                    }
                    return results;
                }

                const int maxItems = 30;
                if (fileQuery.EndsWith("/", StringComparison.Ordinal))
                {
                    string prefix = fileQuery.TrimStart('/');
                    results.Add(new PromptSuggestionItem
                    {
                        Kind = SuggestionKind.DirectoryMention,
                        Title = "[目录] @file:" + prefix,
                        InsertText = "@file:" + prefix + " ",
                        KeepPopupOpen = false,
                        Description = "引用整个目录（目录结构与主要源码）"
                    });

                    // Direct child subdirectories first.
                    for (int i = 0; i < dirCount && results.Count < maxItems; i++)
                    {
                        string d = NormalizeDir(solutionDirs[i]);
                        if (d.Length > prefix.Length && d.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        {
                            string rest = d.Substring(prefix.Length).TrimEnd('/');
                            if (rest.Length > 0 && rest.IndexOf('/') < 0)
                            {
                                results.Add(MakeDirSuggestion(d, "进入子目录"));
                            }
                        }
                    }

                    // Direct child files first, then nested files.
                    var deepFiles = new List<string>();
                    for (int i = 0; i < fileCount && results.Count < maxItems; i++)
                    {
                        string f = (solutionFiles[i] ?? string.Empty).Replace('\\', '/');
                        if (f.Length > prefix.Length && f.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        {
                            string rest = f.Substring(prefix.Length);
                            if (rest.IndexOf('/') < 0)
                            {
                                results.Add(MakeFileSuggestion(f));
                            }
                            else
                            {
                                deepFiles.Add(f);
                            }
                        }
                    }
                    for (int i = 0; i < deepFiles.Count && results.Count < maxItems; i++)
                    {
                        results.Add(MakeFileSuggestion(deepFiles[i]));
                    }
                    return results;
                }

                if (fileQuery.Length == 0)
                {
                    // Root-level directories first, then root-level files, then nested entries.
                    var nestedDirs = new List<string>();
                    for (int i = 0; i < dirCount && results.Count < maxItems; i++)
                    {
                        string d = NormalizeDir(solutionDirs[i]);
                        if (string.IsNullOrEmpty(d)) continue;
                        if (d.TrimEnd('/').IndexOf('/') < 0)
                        {
                            results.Add(MakeDirSuggestion(d, "进入目录或引用该目录"));
                        }
                        else
                        {
                            nestedDirs.Add(d);
                        }
                    }

                    var nestedFiles = new List<string>();
                    for (int i = 0; i < fileCount && results.Count < maxItems; i++)
                    {
                        string f = (solutionFiles[i] ?? string.Empty).Replace('\\', '/');
                        if (string.IsNullOrEmpty(f)) continue;
                        if (f.IndexOf('/') < 0)
                        {
                            results.Add(MakeFileSuggestion(f));
                        }
                        else
                        {
                            nestedFiles.Add(f);
                        }
                    }

                    for (int i = 0; i < nestedDirs.Count && results.Count < maxItems; i++)
                    {
                        results.Add(MakeDirSuggestion(nestedDirs[i], "进入目录或引用该目录"));
                    }
                    for (int i = 0; i < nestedFiles.Count && results.Count < maxItems; i++)
                    {
                        results.Add(MakeFileSuggestion(nestedFiles[i]));
                    }

                    if (isBareFile)
                    {
                        results.Add(new PromptSuggestionItem
                        {
                            Kind = SuggestionKind.ContextMention,
                            Title = "@current",
                            InsertText = "@current ",
                            Description = "强制附带当前打开文件的完整内容"
                        });
                    }
                    return results;
                }

                // Keyword search: prioritize exact base-name matches before deep path matches.
                var exactDirs = new List<string>();
                var deepDirs = new List<string>();
                for (int i = 0; i < dirCount; i++)
                {
                    string d = NormalizeDir(solutionDirs[i]);
                    if (string.IsNullOrEmpty(d)) continue;
                    string leaf = d.TrimEnd('/');
                    int slash = leaf.LastIndexOf('/');
                    string nameOnly = slash >= 0 ? leaf.Substring(slash + 1) : leaf;
                    if (nameOnly.IndexOf(fileQuery, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        exactDirs.Add(d);
                    }
                    else if (d.IndexOf(fileQuery, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        deepDirs.Add(d);
                    }
                }

                var exactFiles = new List<string>();
                var pathFiles = new List<string>();
                for (int i = 0; i < fileCount; i++)
                {
                    string f = (solutionFiles[i] ?? string.Empty).Replace('\\', '/');
                    if (string.IsNullOrEmpty(f)) continue;
                    int slash = f.LastIndexOf('/');
                    string nameOnly = slash >= 0 ? f.Substring(slash + 1) : f;
                    if (nameOnly.IndexOf(fileQuery, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        exactFiles.Add(f);
                    }
                    else if (f.IndexOf(fileQuery, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        pathFiles.Add(f);
                    }
                }

                for (int i = 0; i < exactDirs.Count && results.Count < maxItems; i++)
                {
                    results.Add(MakeDirSuggestion(exactDirs[i], "进入目录或引用该目录"));
                }
                for (int i = 0; i < exactFiles.Count && results.Count < maxItems; i++)
                {
                    results.Add(MakeFileSuggestion(exactFiles[i]));
                }
                for (int i = 0; i < deepDirs.Count && results.Count < maxItems; i++)
                {
                    results.Add(MakeDirSuggestion(deepDirs[i], "进入目录或引用该目录"));
                }
                for (int i = 0; i < pathFiles.Count && results.Count < maxItems; i++)
                {
                    results.Add(MakeFileSuggestion(pathFiles[i]));
                }
                return results;
            }

            // Outside @file browsing mode: built-in mentions + up to 12 matching dirs/files.
            for (int i = 0; i < BuiltInMentions.Length; i++)
            {
                PromptSuggestionItem item = BuiltInMentions[i];
                string bare = item.Title.Substring(1).TrimEnd(':');
                if (query.Length == 0 ||
                    bare.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    item.Description.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    results.Add(item);
                }
            }

            int addedExtra = 0;
            for (int i = 0; i < dirCount && addedExtra < 6; i++)
            {
                string d = NormalizeDir(solutionDirs[i]);
                if (string.IsNullOrEmpty(d)) continue;
                if (query.Length == 0)
                {
                    if (d.TrimEnd('/').IndexOf('/') < 0)
                    {
                        results.Add(MakeDirSuggestion(d, "进入目录或引用该目录"));
                        addedExtra++;
                    }
                }
                else if (d.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    results.Add(MakeDirSuggestion(d, "进入目录或引用该目录"));
                    addedExtra++;
                }
            }

            int addedFiles = 0;
            for (int i = 0; i < fileCount && addedFiles < 6; i++)
            {
                string f = (solutionFiles[i] ?? string.Empty).Replace('\\', '/');
                if (string.IsNullOrEmpty(f)) continue;
                if (query.Length == 0)
                {
                    if (f.IndexOf('/') < 0)
                    {
                        results.Add(MakeFileSuggestion(f));
                        addedFiles++;
                    }
                }
                else if (f.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    results.Add(MakeFileSuggestion(f));
                    addedFiles++;
                }
            }

            return results;
        }

        private static string NormalizeDir(string rawDir)
        {
            if (string.IsNullOrWhiteSpace(rawDir))
            {
                return string.Empty;
            }
            string d = rawDir.Replace('\\', '/').Trim('/');
            return d.Length == 0 ? string.Empty : (d + "/");
        }

        private static PromptSuggestionItem MakeDirSuggestion(string dirPath, string description)
        {
            return new PromptSuggestionItem
            {
                Kind = SuggestionKind.DirectoryMention,
                Title = "[目录] @file:" + dirPath,
                InsertText = "@file:" + dirPath,
                Description = description,
                ExecuteImmediately = false,
                KeepPopupOpen = true
            };
        }

        private static PromptSuggestionItem MakeFileSuggestion(string filePath)
        {
            return new PromptSuggestionItem
            {
                Kind = SuggestionKind.FileMention,
                Title = "[文件] @file:" + filePath,
                InsertText = "@file:" + filePath + " ",
                Description = "引用工作区文件",
                ExecuteImmediately = false,
                KeepPopupOpen = false
            };
        }

        public static bool TryExpandPromptCommand(
            string rawInput,
            IList<CustomSlashCommand> customCommands,
            ActiveDocumentContext ctx,
            out string expandedPrompt,
            out bool forceIncludeContext,
            out string preferredMode,
            out bool forceIncludeErrors,
            out bool forceIncludeGit)
        {
            expandedPrompt = rawInput ?? string.Empty;
            forceIncludeContext = false;
            preferredMode = string.Empty;
            forceIncludeErrors = false;
            forceIncludeGit = false;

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

            // 1. Check user-defined custom slash templates first.
            if (customCommands != null)
            {
                for (int i = 0; i < customCommands.Count; i++)
                {
                    CustomSlashCommand custom = customCommands[i];
                    if (custom == null)
                    {
                        continue;
                    }

                    string normalized = CustomSlashCommand.NormalizeCommandName(custom.Command);
                    if (!string.Equals(normalized, cmd, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    string template = custom.PromptTemplate ?? string.Empty;
                    bool hasInputPlaceholder = template.IndexOf("{{input}}", StringComparison.OrdinalIgnoreCase) >= 0;
                    string rendered = ReplacePlaceholders(template, extra, ctx);

                    if (!hasInputPlaceholder && !string.IsNullOrEmpty(extra))
                    {
                        rendered = string.IsNullOrEmpty(rendered)
                            ? extra
                            : (rendered.TrimEnd() + "\n\n补充要求：" + extra);
                    }

                    expandedPrompt = string.IsNullOrWhiteSpace(rendered) ? rawInput : rendered.Trim();
                    forceIncludeContext = custom.ForceIncludeContext;
                    preferredMode = (custom.PreferredMode ?? string.Empty).Trim().ToLowerInvariant();
                    return true;
                }
            }

            // 2. Built-in prompt slash commands.
            string baseInstruction;
            switch (cmd)
            {
                case "/explain":
                    baseInstruction = "请用简体中文详细解释以下代码的核心逻辑、关键步骤、边界条件及潜在风险。";
                    forceIncludeContext = true;
                    break;
                case "/fix":
                    baseInstruction = "请分析以下代码中可能存在的 Bug、空引用、异常或逻辑问题，并给出可直接替换的修复方案与说明。";
                    forceIncludeContext = true;
                    break;
                case "/fix-errors":
                    baseInstruction = "请根据当前 Visual Studio 错误列表中的编译错误/警告，逐项定位根因并给出精确的修复方案与代码。";
                    forceIncludeContext = false;
                    forceIncludeErrors = true;
                    break;
                case "/commit":
                    baseInstruction = "请根据以下 Git 状态与 diff 变更，生成清晰、符合 Conventional Commits 规范的 Commit Message（提供 1 个推荐版和 1 个简短版），如发现潜在风险请一并提醒。";
                    forceIncludeContext = false;
                    forceIncludeGit = true;
                    break;
                case "/refactor":
                    baseInstruction = "请重构以下代码以提升可读性、可维护性和性能，保持原有外部行为不变，并给出重构要点说明。";
                    forceIncludeContext = true;
                    break;
                case "/tests":
                    baseInstruction = "请为以下代码编写完整、可编译的单元测试，覆盖正常路径、边界情况和异常场景。";
                    forceIncludeContext = true;
                    break;
                case "/doc":
                    baseInstruction = "请为以下代码补充规范的中文文档注释（如 C# XML 注释）及必要的关键逻辑行内注释。";
                    forceIncludeContext = true;
                    break;
                case "/review":
                    baseInstruction = "请对以下代码进行严格 Code Review，按严重程度列出问题（正确性、并发/线程安全、性能、安全性、代码风格）并给出改进代码。";
                    forceIncludeContext = true;
                    break;
                default:
                    return false;
            }

            expandedPrompt = string.IsNullOrEmpty(extra)
                ? baseInstruction
                : (baseInstruction + "\n\n补充要求：" + extra);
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

        public static string BuildHelpMarkdown(IList<CustomSlashCommand> customCommands, ShortcutSettings shortcuts)
        {
            var sb = new StringBuilder();
            sb.AppendLine("可用内置 `/` 斜杠指令：");
            for (int i = 0; i < SlashCommands.Length; i++)
            {
                sb.AppendLine("• `" + SlashCommands[i].Command + "` — " + SlashCommands[i].Description);
            }

            if (customCommands != null && customCommands.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("已配置的自定义 `/` 指令模板（可在“设置 → 自定义指令 (/)”中管理）：");
                for (int i = 0; i < customCommands.Count; i++)
                {
                    CustomSlashCommand cmd = customCommands[i];
                    if (cmd == null)
                    {
                        continue;
                    }
                    string normalized = CustomSlashCommand.NormalizeCommandName(cmd.Command);
                    if (!string.IsNullOrEmpty(normalized))
                    {
                        sb.AppendLine("• `" + normalized + "` — " + (string.IsNullOrWhiteSpace(cmd.Description) ? "自定义模板" : cmd.Description));
                    }
                }
            }

            sb.AppendLine();
            sb.AppendLine("可用 `@` 上下文引用：");
            sb.AppendLine("• `@file` / `@file:<目录或文件路径>` — 浏览并引用工作区目录或指定文件（支持逐级进入目录）");
            sb.AppendLine("• `@current` — 强制附带当前打开文件的完整内容");
            sb.AppendLine("• `@selection` — 强制附带当前编辑器选中的代码");
            sb.AppendLine("• `@workspace` — 附带解决方案目录结构");
            sb.AppendLine("• `@errors` — 附带当前 Visual Studio 错误列表中的编译错误与警告");
            sb.AppendLine("• `@git` — 附带当前仓库的 git status 与 git diff 变更");

            if (shortcuts != null)
            {
                sb.AppendLine();
                sb.AppendLine("常用窗口快捷键（可在“设置 → 快捷键”中自定义）：");
                sb.AppendLine("• 发送：" + (shortcuts.SendWithCtrlEnter ? "Ctrl+Enter（Enter 换行）" : "Enter（Shift+Enter 换行）"));
                sb.AppendLine("• 新会话：" + DisplayKey(shortcuts.NewSessionShortcut) +
                              " · 历史：" + DisplayKey(shortcuts.ToggleHistoryShortcut) +
                              " · 导出 MD：" + DisplayKey(shortcuts.ExportMarkdownShortcut) +
                              " · 切换模式：" + DisplayKey(shortcuts.SwitchModeShortcut));
            }

            return sb.ToString().TrimEnd();
        }

        private static string ReplacePlaceholders(string template, string input, ActiveDocumentContext ctx)
        {
            if (string.IsNullOrEmpty(template))
            {
                return string.Empty;
            }

            string file = ctx == null ? string.Empty : (ctx.RelativePath ?? string.Empty);
            string lang = ctx == null ? string.Empty : (ctx.LanguageName ?? string.Empty);
            string selection = ctx == null ? string.Empty : (ctx.SelectedText ?? string.Empty);

            string result = template;
            result = ReplaceIgnoreCase(result, "{{input}}", input ?? string.Empty);
            result = ReplaceIgnoreCase(result, "{{file}}", file);
            result = ReplaceIgnoreCase(result, "{{language}}", lang);
            result = ReplaceIgnoreCase(result, "{{selection}}", selection);
            return result;
        }

        private static string ReplaceIgnoreCase(string source, string token, string replacement)
        {
            int idx = source.IndexOf(token, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
            {
                return source;
            }

            var sb = new StringBuilder(source.Length);
            int pos = 0;
            while (idx >= 0)
            {
                sb.Append(source, pos, idx - pos);
                sb.Append(replacement);
                pos = idx + token.Length;
                idx = source.IndexOf(token, pos, StringComparison.OrdinalIgnoreCase);
            }
            sb.Append(source, pos, source.Length - pos);
            return sb.ToString();
        }

        private static string DisplayKey(string gesture)
        {
            return string.IsNullOrWhiteSpace(gesture) ? "未绑定" : gesture;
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
