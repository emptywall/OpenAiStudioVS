using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace OpenAiStudioVS.Settings
{
    public enum CompletionApiMode
    {
        OpenAiChatFim = 0,
        OpenAiLegacyCompletionsFim = 1,
        OllamaGenerateFim = 2
    }

    public sealed class CustomSlashCommand
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Command { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string PromptTemplate { get; set; } = string.Empty;
        public bool ForceIncludeContext { get; set; } = true;
        public string PreferredMode { get; set; } = string.Empty;

        public static string NormalizeCommandName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return string.Empty;
            }

            string trimmed = raw.Trim();
            var chars = new char[trimmed.Length];
            int count = 0;
            for (int i = 0; i < trimmed.Length; i++)
            {
                char c = trimmed[i];
                if (!char.IsWhiteSpace(c))
                {
                    chars[count++] = c;
                }
            }

            if (count == 0)
            {
                return string.Empty;
            }

            string compact = new string(chars, 0, count).ToLowerInvariant();
            if (!compact.StartsWith("/", StringComparison.Ordinal))
            {
                compact = "/" + compact;
            }

            return compact == "/" ? string.Empty : compact;
        }

        public CustomSlashCommand Clone(bool newId = false)
        {
            return new CustomSlashCommand
            {
                Id = newId ? Guid.NewGuid().ToString("N") : Id,
                Command = Command,
                Description = Description,
                PromptTemplate = PromptTemplate,
                ForceIncludeContext = ForceIncludeContext,
                PreferredMode = PreferredMode ?? string.Empty
            };
        }

        public override string ToString()
        {
            string cmd = string.IsNullOrWhiteSpace(Command) ? "/(未命名)" : Command;
            return string.IsNullOrWhiteSpace(Description) ? cmd : (cmd + " — " + Description);
        }
    }

    public sealed class ShortcutSettings
    {
        public bool SendWithCtrlEnter { get; set; } = false;
        public bool EnableTabAcceptCompletion { get; set; } = true;
        public bool EnableWordAcceptCompletion { get; set; } = true;

        public string NewSessionShortcut { get; set; } = "Ctrl+N";
        public string ToggleHistoryShortcut { get; set; } = "Ctrl+H";
        public string ExportMarkdownShortcut { get; set; } = "Ctrl+Shift+E";
        public string SwitchModeShortcut { get; set; } = "Ctrl+Shift+M";
        public string FocusInputShortcut { get; set; } = "Ctrl+L";
        public string ClearSessionShortcut { get; set; } = "Ctrl+Shift+K";
        public string OpenSettingsShortcut { get; set; } = "Ctrl+,";

        public ShortcutSettings Clone()
        {
            return new ShortcutSettings
            {
                SendWithCtrlEnter = SendWithCtrlEnter,
                EnableTabAcceptCompletion = EnableTabAcceptCompletion,
                EnableWordAcceptCompletion = EnableWordAcceptCompletion,
                NewSessionShortcut = NewSessionShortcut ?? string.Empty,
                ToggleHistoryShortcut = ToggleHistoryShortcut ?? string.Empty,
                ExportMarkdownShortcut = ExportMarkdownShortcut ?? string.Empty,
                SwitchModeShortcut = SwitchModeShortcut ?? string.Empty,
                FocusInputShortcut = FocusInputShortcut ?? string.Empty,
                ClearSessionShortcut = ClearSessionShortcut ?? string.Empty,
                OpenSettingsShortcut = OpenSettingsShortcut ?? string.Empty
            };
        }

        public static ShortcutSettings CreateDefault()
        {
            return new ShortcutSettings
            {
                SendWithCtrlEnter = false,
                EnableTabAcceptCompletion = true,
                EnableWordAcceptCompletion = true,
                NewSessionShortcut = "Ctrl+N",
                ToggleHistoryShortcut = "Ctrl+H",
                ExportMarkdownShortcut = "Ctrl+Shift+E",
                SwitchModeShortcut = "Ctrl+Shift+M",
                FocusInputShortcut = "Ctrl+L",
                ClearSessionShortcut = "Ctrl+Shift+K",
                OpenSettingsShortcut = "Ctrl+,"
            };
        }
    }

    public sealed class ModelProfile
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "DeepSeek / OpenAI 兼容";
        public string BaseUrl { get; set; } = "https://api.deepseek.com/v1";
        public string EncryptedApiKey { get; set; } = string.Empty;

        [JsonIgnore]
        public string ApiKey { get; set; } = string.Empty;

        public string ChatModel { get; set; } = "deepseek-chat";

        // Optional independent endpoint/key/model for low-latency FIM inline code completion.
        public string CompletionBaseUrl { get; set; } = string.Empty;
        public string EncryptedCompletionApiKey { get; set; } = string.Empty;

        [JsonIgnore]
        public string CompletionApiKey { get; set; } = string.Empty;

        public string CompletionModel { get; set; } = string.Empty;
        public CompletionApiMode CompletionMode { get; set; } = CompletionApiMode.OpenAiChatFim;

        public double Temperature { get; set; } = 0.2;
        public int MaxChatTokens { get; set; } = 0;
        public int MaxCompletionTokens { get; set; } = 256;
        public string ExtraHeadersJson { get; set; } = string.Empty;

        [JsonIgnore]
        public string EffectiveCompletionBaseUrl
        {
            get
            {
                return string.IsNullOrWhiteSpace(CompletionBaseUrl) ? BaseUrl : CompletionBaseUrl.Trim();
            }
        }

        [JsonIgnore]
        public string EffectiveCompletionApiKey
        {
            get
            {
                return string.IsNullOrWhiteSpace(CompletionApiKey) ? ApiKey : CompletionApiKey;
            }
        }

        [JsonIgnore]
        public string EffectiveCompletionModel
        {
            get
            {
                return string.IsNullOrWhiteSpace(CompletionModel) ? ChatModel : CompletionModel.Trim();
            }
        }

        public ModelProfile Clone(bool newId = false)
        {
            return new ModelProfile
            {
                Id = newId ? Guid.NewGuid().ToString("N") : Id,
                Name = Name,
                BaseUrl = BaseUrl,
                EncryptedApiKey = EncryptedApiKey,
                ApiKey = ApiKey,
                ChatModel = ChatModel,
                CompletionBaseUrl = CompletionBaseUrl,
                EncryptedCompletionApiKey = EncryptedCompletionApiKey,
                CompletionApiKey = CompletionApiKey,
                CompletionModel = CompletionModel,
                CompletionMode = CompletionMode,
                Temperature = Temperature,
                MaxChatTokens = MaxChatTokens,
                MaxCompletionTokens = MaxCompletionTokens,
                ExtraHeadersJson = ExtraHeadersJson
            };
        }

        public override string ToString()
        {
            return string.IsNullOrWhiteSpace(Name) ? ChatModel : Name;
        }
    }

    public sealed class PluginSettings
    {
        public string ActiveProfileId { get; set; } = string.Empty;
        public List<ModelProfile> Profiles { get; set; } = new List<ModelProfile>();

        public bool EnableAutoCompletion { get; set; } = true;
        public int CompletionDebounceMs { get; set; } = 450;
        public int MaxCompletionLines { get; set; } = 12;
        public int CompletionTimeoutSeconds { get; set; } = 15;
        public int ChatTimeoutSeconds { get; set; } = 180;
        public bool EnableAgentAutoApply { get; set; } = false;
        public bool EnableFileLog { get; set; } = false;

        public ShortcutSettings Shortcuts { get; set; } = ShortcutSettings.CreateDefault();
        public List<CustomSlashCommand> CustomCommands { get; set; }
        public string CustomSystemPrompt { get; set; } = string.Empty;
        public bool AutoLoadProjectRules { get; set; } = true;
        public int MaxHistoryMessages { get; set; } = 40;
        public int MaxAgentIterations { get; set; } = 25;

        public ModelProfile GetActiveProfile()
        {
            if (Profiles == null || Profiles.Count == 0)
            {
                return null;
            }

            foreach (ModelProfile p in Profiles)
            {
                if (string.Equals(p.Id, ActiveProfileId, StringComparison.OrdinalIgnoreCase))
                {
                    return p;
                }
            }

            return Profiles[0];
        }

        public PluginSettings Clone()
        {
            var copy = new PluginSettings
            {
                ActiveProfileId = ActiveProfileId,
                Profiles = new List<ModelProfile>(),
                EnableAutoCompletion = EnableAutoCompletion,
                CompletionDebounceMs = CompletionDebounceMs,
                MaxCompletionLines = MaxCompletionLines,
                CompletionTimeoutSeconds = CompletionTimeoutSeconds,
                ChatTimeoutSeconds = ChatTimeoutSeconds,
                EnableAgentAutoApply = EnableAgentAutoApply,
                EnableFileLog = EnableFileLog,
                Shortcuts = Shortcuts == null ? ShortcutSettings.CreateDefault() : Shortcuts.Clone(),
                CustomCommands = CustomCommands == null ? null : new List<CustomSlashCommand>(),
                CustomSystemPrompt = CustomSystemPrompt ?? string.Empty,
                AutoLoadProjectRules = AutoLoadProjectRules,
                MaxHistoryMessages = MaxHistoryMessages,
                MaxAgentIterations = MaxAgentIterations
            };

            if (Profiles != null)
            {
                foreach (ModelProfile p in Profiles)
                {
                    copy.Profiles.Add(p.Clone(false));
                }
            }

            if (CustomCommands != null && copy.CustomCommands != null)
            {
                foreach (CustomSlashCommand cmd in CustomCommands)
                {
                    if (cmd != null)
                    {
                        copy.CustomCommands.Add(cmd.Clone(false));
                    }
                }
            }

            return copy;
        }

        public static List<CustomSlashCommand> CreateDefaultCustomCommands()
        {
            return new List<CustomSlashCommand>
            {
                new CustomSlashCommand
                {
                    Id = "tpl-perf",
                    Command = "/perf",
                    Description = "性能分析与热点优化建议",
                    PromptTemplate = "请分析以下 {{language}} 代码（文件：{{file}}）的性能瓶颈、内存分配、算法复杂度及 I/O 或锁竞争问题，给出可落地的优化方案和重构代码。\n\n补充要求：{{input}}",
                    ForceIncludeContext = true,
                    PreferredMode = string.Empty
                },
                new CustomSlashCommand
                {
                    Id = "tpl-security",
                    Command = "/security",
                    Description = "安全审计（注入/越权/凭证泄露/竞态）",
                    PromptTemplate = "请对以下 {{language}} 代码（文件：{{file}}）进行安全审计，重点检查注入风险、路径遍历、反序列化、越权访问、硬编码凭证泄露和并发竞态条件，按风险等级给出修复代码。\n\n补充关注：{{input}}",
                    ForceIncludeContext = true,
                    PreferredMode = string.Empty
                },
                new CustomSlashCommand
                {
                    Id = "tpl-translate",
                    Command = "/translate",
                    Description = "翻译注释、命名或文案（中/英）",
                    PromptTemplate = "请将以下代码中的注释、文档或字符串文案准确翻译为规范的专业技术语言（默认英文→简体中文；如已为中文则译为地道英文），保留代码逻辑不变。\n\n目标要求：{{input}}",
                    ForceIncludeContext = true,
                    PreferredMode = string.Empty
                }
            };
        }

        public static PluginSettings CreateDefault()
        {
            var deepSeek = new ModelProfile
            {
                Id = "preset-deepseek",
                Name = "DeepSeek 官方 / OpenAI 兼容",
                BaseUrl = "https://api.deepseek.com/v1",
                ChatModel = "deepseek-chat",
                CompletionModel = "deepseek-chat",
                CompletionMode = CompletionApiMode.OpenAiChatFim,
                Temperature = 0.2,
                MaxChatTokens = 0,
                MaxCompletionTokens = 256
            };

            var gateway = new ModelProfile
            {
                Id = "preset-gateway",
                Name = "第三方网关 (New API / LiteLLM / OpenRouter)",
                BaseUrl = "http://localhost:4000/v1",
                ChatModel = "gpt-4.1",
                CompletionModel = "qwen2.5-coder",
                CompletionMode = CompletionApiMode.OpenAiChatFim,
                Temperature = 0.2,
                MaxChatTokens = 0,
                MaxCompletionTokens = 256
            };

            var ollama = new ModelProfile
            {
                Id = "preset-ollama",
                Name = "本地 Ollama (FIM 补全推荐)",
                BaseUrl = "http://localhost:11434/v1",
                ChatModel = "qwen2.5-coder:7b",
                CompletionBaseUrl = "http://localhost:11434",
                CompletionModel = "qwen2.5-coder:1.5b",
                CompletionMode = CompletionApiMode.OllamaGenerateFim,
                Temperature = 0.2,
                MaxChatTokens = 0,
                MaxCompletionTokens = 256
            };

            return new PluginSettings
            {
                ActiveProfileId = deepSeek.Id,
                Profiles = new List<ModelProfile> { deepSeek, gateway, ollama },
                EnableAutoCompletion = true,
                CompletionDebounceMs = 450,
                MaxCompletionLines = 12,
                CompletionTimeoutSeconds = 15,
                ChatTimeoutSeconds = 180,
                EnableAgentAutoApply = false,
                EnableFileLog = false,
                Shortcuts = ShortcutSettings.CreateDefault(),
                CustomCommands = CreateDefaultCustomCommands(),
                CustomSystemPrompt = string.Empty,
                AutoLoadProjectRules = true,
                MaxHistoryMessages = 40,
                MaxAgentIterations = 25
            };
        }
    }
}
