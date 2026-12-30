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
        public int MaxChatTokens { get; set; } = 4096;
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
                EnableFileLog = EnableFileLog
            };

            if (Profiles != null)
            {
                foreach (ModelProfile p in Profiles)
                {
                    copy.Profiles.Add(p.Clone(false));
                }
            }

            return copy;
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
                MaxChatTokens = 4096,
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
                MaxChatTokens = 4096,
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
                MaxChatTokens = 4096,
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
                EnableFileLog = false
            };
        }
    }
}
