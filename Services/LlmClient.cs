using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OpenAiStudioVS.Infrastructure;
using OpenAiStudioVS.Settings;

namespace OpenAiStudioVS.Services
{
    public sealed class LlmClient
    {
        private static readonly HttpClient SharedHttpClient;

        static LlmClient()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            SharedHttpClient = new HttpClient
            {
                Timeout = Timeout.InfiniteTimeSpan
            };
        }

        public async Task<ChatTurnResult> StreamChatAsync(
            ModelProfile profile,
            IList<ChatMessage> messages,
            JArray tools,
            Action<ChatStreamDelta> onDelta,
            int timeoutSeconds,
            CancellationToken cancellationToken)
        {
            if (profile == null)
            {
                throw new InvalidOperationException("请先配置并选择一个模型配置文件。");
            }

            string endpoint = BuildChatEndpoint(profile.BaseUrl);
            var payload = new JObject
            {
                ["model"] = profile.ChatModel ?? string.Empty,
                ["messages"] = SerializeMessages(messages),
                ["temperature"] = profile.Temperature,
                ["stream"] = true
            };

            if (profile.MaxChatTokens > 0)
            {
                payload["max_tokens"] = profile.MaxChatTokens;
            }

            if (tools != null && tools.Count > 0)
            {
                payload["tools"] = tools;
                payload["tool_choice"] = "auto";
            }

            using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Max(15, timeoutSeconds)));
                CancellationToken ct = timeoutCts.Token;

                using (var request = new HttpRequestMessage(HttpMethod.Post, endpoint))
                {
                    ApplyHeaders(request, profile.ApiKey, profile.ExtraHeadersJson);
                    request.Content = new StringContent(payload.ToString(Formatting.None), Encoding.UTF8, "application/json");

                    HttpResponseMessage response = null;
                    try
                    {
                        response = await SharedHttpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        if (cancellationToken.IsCancellationRequested)
                        {
                            throw;
                        }
                        throw new TimeoutException("模型对话请求超时 (" + timeoutSeconds + "s)。");
                    }

                    using (response)
                    using (ct.Register(delegate
                    {
                        try { response.Dispose(); } catch { }
                    }))
                    {
                        if (!response.IsSuccessStatusCode)
                        {
                            string errorBody = await SafeReadStringAsync(response).ConfigureAwait(false);
                            throw new InvalidOperationException(
                                string.Format("HTTP {0} ({1}): {2}", (int)response.StatusCode, endpoint, Truncate(errorBody, 600)));
                        }

                        var contentBuilder = new StringBuilder();
                        var reasoningBuilder = new StringBuilder();
                        var toolCallsByIndex = new SortedDictionary<int, ToolCallInfo>();
                        string finishReason = string.Empty;
                        bool sawDone = false;
                        string streamError = string.Empty;

                        string mediaType = response.Content.Headers.ContentType == null
                            ? string.Empty
                            : response.Content.Headers.ContentType.MediaType ?? string.Empty;

                        bool isJsonResponse = mediaType.IndexOf("application/json", StringComparison.OrdinalIgnoreCase) >= 0;

                        // Handle gateways that ignore stream=true and return standard JSON.
                        if (isJsonResponse)
                        {
                            string json = await SafeReadStringAsync(response).ConfigureAwait(false);
                            ParseNonStreamingChatResponse(json, contentBuilder, reasoningBuilder, toolCallsByIndex, ref finishReason);
                            if (contentBuilder.Length > 0 || reasoningBuilder.Length > 0)
                            {
                                onDelta?.Invoke(new ChatStreamDelta
                                {
                                    ContentDelta = contentBuilder.ToString(),
                                    ReasoningDelta = reasoningBuilder.ToString()
                                });
                            }
                        }
                        else
                        {
                            try
                            {
                                using (Stream stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                                using (var reader = new StreamReader(stream, Encoding.UTF8))
                                {
                                    while (!ct.IsCancellationRequested)
                                    {
                                        string line = await reader.ReadLineAsync().ConfigureAwait(false);
                                        if (line == null)
                                        {
                                            break;
                                        }

                                        if (line.Length == 0 || line.StartsWith(":", StringComparison.Ordinal))
                                        {
                                            continue;
                                        }

                                        if (!line.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                                        {
                                            continue;
                                        }

                                        string data = line.Substring(5).Trim();
                                        if (string.Equals(data, "[DONE]", StringComparison.Ordinal))
                                        {
                                            sawDone = true;
                                            break;
                                        }

                                        ParseSseChunk(data, contentBuilder, reasoningBuilder, toolCallsByIndex, ref finishReason, ref streamError, onDelta);
                                        if (!string.IsNullOrEmpty(streamError))
                                        {
                                            break;
                                        }
                                    }
                                }
                            }
                            catch (Exception) when (ct.IsCancellationRequested)
                            {
                                if (cancellationToken.IsCancellationRequested)
                                {
                                    throw new OperationCanceledException(cancellationToken);
                                }
                                throw new TimeoutException("模型流式响应超时 (" + timeoutSeconds + "s)。");
                            }
                        }

                        bool streamTruncated = !isJsonResponse &&
                                               !sawDone &&
                                               string.IsNullOrEmpty(finishReason) &&
                                               string.IsNullOrEmpty(streamError);

                        var result = new ChatTurnResult
                        {
                            Content = contentBuilder.ToString(),
                            Reasoning = reasoningBuilder.ToString(),
                            FinishReason = finishReason,
                            SawDone = sawDone,
                            StreamTruncated = streamTruncated,
                            StreamError = streamError
                        };

                        foreach (KeyValuePair<int, ToolCallInfo> kv in toolCallsByIndex)
                        {
                            result.ToolCalls.Add(kv.Value);
                        }

                        OutputLogger.Info(
                            "Chat",
                            string.Format(
                                "Stream ended: model={0} finishReason={1} sawDone={2} contentLen={3} reasoningLen={4} toolCalls={5} truncated={6} error={7}",
                                profile.ChatModel,
                                string.IsNullOrEmpty(finishReason) ? "(empty)" : finishReason,
                                sawDone,
                                result.Content.Length,
                                result.Reasoning.Length,
                                result.ToolCalls.Count,
                                streamTruncated,
                                string.IsNullOrEmpty(streamError) ? "(none)" : Truncate(streamError, 160)));

                        return result;
                    }
                }
            }
        }

        public async Task<string> GetCompletionAsync(
            ModelProfile profile,
            CompletionRequest requestModel,
            int timeoutSeconds,
            CancellationToken cancellationToken)
        {
            if (profile == null)
            {
                return null;
            }

            string baseUrl = profile.EffectiveCompletionBaseUrl;
            string apiKey = profile.EffectiveCompletionApiKey;
            string model = profile.EffectiveCompletionModel;
            if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(model))
            {
                return null;
            }

            string endpoint;
            JObject payload;

            switch (profile.CompletionMode)
            {
                case CompletionApiMode.OllamaGenerateFim:
                    endpoint = BuildOllamaGenerateEndpoint(baseUrl);
                    payload = new JObject
                    {
                        ["model"] = model,
                        ["prompt"] = requestModel.Prefix ?? string.Empty,
                        ["suffix"] = requestModel.Suffix ?? string.Empty,
                        ["stream"] = false,
                        ["options"] = new JObject
                        {
                            ["temperature"] = 0.1,
                            ["top_p"] = 0.95,
                            ["num_predict"] = requestModel.MaxTokens > 0 ? requestModel.MaxTokens : 256,
                            ["stop"] = new JArray(requestModel.StopSequences ?? new List<string>())
                        }
                    };
                    break;

                case CompletionApiMode.OpenAiLegacyCompletionsFim:
                    endpoint = BuildLegacyCompletionsEndpoint(baseUrl);
                    payload = new JObject
                    {
                        ["model"] = model,
                        ["prompt"] = requestModel.Prefix ?? string.Empty,
                        ["suffix"] = requestModel.Suffix ?? string.Empty,
                        ["max_tokens"] = requestModel.MaxTokens > 0 ? requestModel.MaxTokens : 256,
                        ["temperature"] = 0.1,
                        ["stream"] = false
                    };
                    if (requestModel.StopSequences != null && requestModel.StopSequences.Count > 0)
                    {
                        payload["stop"] = new JArray(requestModel.StopSequences);
                    }
                    break;

                default:
                    endpoint = BuildChatEndpoint(baseUrl);
                    string lang = string.IsNullOrWhiteSpace(requestModel.LanguageName) ? "code" : requestModel.LanguageName;
                    string fileName = string.IsNullOrWhiteSpace(requestModel.FilePath) ? "untitled" : Path.GetFileName(requestModel.FilePath);
                    string sysPrompt =
                        "You are an inline code completion engine (Fill-in-the-Middle). " +
                        "Output ONLY the exact code to insert at <CURSOR>. " +
                        "Do NOT repeat existing code before or after <CURSOR>, do NOT add explanations, and do NOT wrap in markdown code fences.";
                    string userPrompt =
                        "Language: " + lang + "\n" +
                        "File: " + fileName + "\n" +
                        "<PREFIX>\n" + (requestModel.Prefix ?? string.Empty) + "\n</PREFIX>\n" +
                        "<SUFFIX>\n" + (requestModel.Suffix ?? string.Empty) + "\n</SUFFIX>\n" +
                        "Complete the code at <CURSOR> (between </PREFIX> and <SUFFIX>). Output raw code only:";

                    payload = new JObject
                    {
                        ["model"] = model,
                        ["messages"] = new JArray
                        {
                            new JObject { ["role"] = "system", ["content"] = sysPrompt },
                            new JObject { ["role"] = "user", ["content"] = userPrompt }
                        },
                        ["temperature"] = 0.1,
                        ["max_tokens"] = requestModel.MaxTokens > 0 ? requestModel.MaxTokens : 256,
                        ["stream"] = false
                    };
                    if (requestModel.StopSequences != null && requestModel.StopSequences.Count > 0)
                    {
                        payload["stop"] = new JArray(requestModel.StopSequences);
                    }
                    break;
            }

            using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Max(3, timeoutSeconds)));
                using (var request = new HttpRequestMessage(HttpMethod.Post, endpoint))
                {
                    ApplyHeaders(request, apiKey, profile.ExtraHeadersJson);
                    request.Content = new StringContent(payload.ToString(Formatting.None), Encoding.UTF8, "application/json");

                    using (HttpResponseMessage response = await SharedHttpClient.SendAsync(request, timeoutCts.Token).ConfigureAwait(false))
                    {
                        string body = await SafeReadStringAsync(response).ConfigureAwait(false);
                        if (!response.IsSuccessStatusCode)
                        {
                            OutputLogger.Warn("Completion", string.Format("HTTP {0} from {1}: {2}", (int)response.StatusCode, endpoint, Truncate(body, 250)));
                            return null;
                        }

                        JObject parsed = JObject.Parse(body);
                        if (profile.CompletionMode == CompletionApiMode.OllamaGenerateFim)
                        {
                            return (string)parsed["response"];
                        }

                        JArray choices = parsed["choices"] as JArray;
                        if (choices == null || choices.Count == 0)
                        {
                            return null;
                        }

                        if (profile.CompletionMode == CompletionApiMode.OpenAiLegacyCompletionsFim)
                        {
                            return (string)choices[0]["text"];
                        }

                        return (string)choices[0]["message"]?["content"];
                    }
                }
            }
        }

        public async Task<List<string>> FetchModelsAsync(
            string baseUrl,
            string apiKey,
            string extraHeadersJson,
            bool isOllamaNative,
            CancellationToken cancellationToken)
        {
            string endpoint = isOllamaNative ? BuildOllamaTagsEndpoint(baseUrl) : BuildModelsEndpoint(baseUrl);
            using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));
                using (var request = new HttpRequestMessage(HttpMethod.Get, endpoint))
                {
                    ApplyHeaders(request, apiKey, extraHeadersJson);
                    using (HttpResponseMessage response = await SharedHttpClient.SendAsync(request, timeoutCts.Token).ConfigureAwait(false))
                    {
                        string body = await SafeReadStringAsync(response).ConfigureAwait(false);
                        if (!response.IsSuccessStatusCode)
                        {
                            throw new InvalidOperationException(
                                string.Format("HTTP {0} ({1}): {2}", (int)response.StatusCode, endpoint, Truncate(body, 400)));
                        }

                        var result = new List<string>();
                        JObject parsed = JObject.Parse(body);
                        JArray list = isOllamaNative ? parsed["models"] as JArray : parsed["data"] as JArray;
                        if (list != null)
                        {
                            foreach (JToken item in list)
                            {
                                string id = isOllamaNative ? (string)item["name"] : (string)item["id"];
                                if (!string.IsNullOrWhiteSpace(id))
                                {
                                    result.Add(id);
                                }
                            }
                        }

                        result.Sort(StringComparer.OrdinalIgnoreCase);
                        return result;
                    }
                }
            }
        }

        public static string BuildChatEndpoint(string baseUrl)
        {
            string u = NormalizeBaseUrl(baseUrl);
            if (u.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
            {
                return u;
            }
            if (u.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
            {
                return u + "/chat/completions";
            }
            return u + "/v1/chat/completions";
        }

        public static string BuildLegacyCompletionsEndpoint(string baseUrl)
        {
            string u = NormalizeBaseUrl(baseUrl);
            if (u.EndsWith("/completions", StringComparison.OrdinalIgnoreCase) &&
                !u.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
            {
                return u;
            }
            if (u.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
            {
                return u.Substring(0, u.Length - "/chat/completions".Length) + "/completions";
            }
            if (u.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
            {
                return u + "/completions";
            }
            return u + "/v1/completions";
        }

        public static string BuildModelsEndpoint(string baseUrl)
        {
            string u = NormalizeBaseUrl(baseUrl);
            if (u.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
            {
                return u.Substring(0, u.Length - "/chat/completions".Length) + "/models";
            }
            if (u.EndsWith("/completions", StringComparison.OrdinalIgnoreCase))
            {
                return u.Substring(0, u.Length - "/completions".Length) + "/models";
            }
            if (u.EndsWith("/models", StringComparison.OrdinalIgnoreCase))
            {
                return u;
            }
            if (u.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
            {
                return u + "/models";
            }
            return u + "/v1/models";
        }

        public static string BuildOllamaGenerateEndpoint(string baseUrl)
        {
            string u = NormalizeBaseUrl(baseUrl);
            if (u.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
            {
                u = u.Substring(0, u.Length - 3);
            }
            if (u.EndsWith("/api/generate", StringComparison.OrdinalIgnoreCase))
            {
                return u;
            }
            return u + "/api/generate";
        }

        public static string BuildOllamaTagsEndpoint(string baseUrl)
        {
            string u = NormalizeBaseUrl(baseUrl);
            if (u.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
            {
                u = u.Substring(0, u.Length - 3);
            }
            if (u.EndsWith("/api/tags", StringComparison.OrdinalIgnoreCase))
            {
                return u;
            }
            return u + "/api/tags";
        }

        private static string NormalizeBaseUrl(string baseUrl)
        {
            string trimmed = (baseUrl ?? string.Empty).Trim().TrimEnd('/');
            if (string.IsNullOrEmpty(trimmed))
            {
                throw new InvalidOperationException("API Base URL 不能为空。");
            }
            return trimmed;
        }

        private static JArray SerializeMessages(IList<ChatMessage> messages)
        {
            var array = new JArray();
            if (messages == null)
            {
                return array;
            }

            foreach (ChatMessage msg in messages)
            {
                var obj = new JObject
                {
                    ["role"] = msg.Role ?? "user"
                };

                if (string.Equals(msg.Role, "tool", StringComparison.OrdinalIgnoreCase))
                {
                    obj["tool_call_id"] = msg.ToolCallId ?? string.Empty;
                    obj["content"] = msg.Content ?? string.Empty;
                    if (!string.IsNullOrEmpty(msg.Name))
                    {
                        obj["name"] = msg.Name;
                    }
                }
                else
                {
                    obj["content"] = msg.Content ?? string.Empty;
                    if (msg.ToolCalls != null && msg.ToolCalls.Count > 0)
                    {
                        if (!string.IsNullOrEmpty(msg.ReasoningContent))
                        {
                            obj["reasoning_content"] = msg.ReasoningContent;
                        }
                        var calls = new JArray();
                        foreach (ToolCallInfo tc in msg.ToolCalls)
                        {
                            calls.Add(new JObject
                            {
                                ["id"] = tc.Id ?? string.Empty,
                                ["type"] = "function",
                                ["function"] = new JObject
                                {
                                    ["name"] = tc.Name ?? string.Empty,
                                    ["arguments"] = string.IsNullOrEmpty(tc.Arguments) ? "{}" : tc.Arguments
                                }
                            });
                        }
                        obj["tool_calls"] = calls;
                    }
                }

                array.Add(obj);
            }

            return array;
        }

        private static void ParseSseChunk(
            string data,
            StringBuilder contentBuilder,
            StringBuilder reasoningBuilder,
            SortedDictionary<int, ToolCallInfo> toolCallsByIndex,
            ref string finishReason,
            ref string streamError,
            Action<ChatStreamDelta> onDelta)
        {
            JObject obj;
            try
            {
                obj = JObject.Parse(data);
            }
            catch
            {
                return;
            }

            JToken errorToken = obj["error"];
            if (errorToken != null && errorToken.Type != JTokenType.Null)
            {
                streamError = (string)errorToken["message"] ?? errorToken.ToString(Formatting.None);
                return;
            }

            JArray choices = obj["choices"] as JArray;
            if (choices == null || choices.Count == 0)
            {
                return;
            }

            JObject choice = choices[0] as JObject;
            if (choice == null)
            {
                return;
            }

            string fr = (string)choice["finish_reason"];
            if (!string.IsNullOrEmpty(fr))
            {
                finishReason = fr;
            }

            JObject delta = choice["delta"] as JObject;
            if (delta == null)
            {
                return;
            }

            string contentDelta = (string)delta["content"] ?? string.Empty;
            string reasoningDelta = (string)delta["reasoning_content"] ?? (string)delta["reasoning"] ?? string.Empty;

            if (contentDelta.Length > 0)
            {
                contentBuilder.Append(contentDelta);
            }
            if (reasoningDelta.Length > 0)
            {
                reasoningBuilder.Append(reasoningDelta);
            }

            JArray toolCallDeltas = delta["tool_calls"] as JArray;
            if (toolCallDeltas != null)
            {
                foreach (JToken tcToken in toolCallDeltas)
                {
                    JObject tcObj = tcToken as JObject;
                    if (tcObj == null)
                    {
                        continue;
                    }

                    int index = tcObj["index"] == null ? 0 : tcObj["index"].Value<int>();
                    if (!toolCallsByIndex.TryGetValue(index, out ToolCallInfo existing))
                    {
                        existing = new ToolCallInfo();
                        toolCallsByIndex[index] = existing;
                    }

                    string id = (string)tcObj["id"];
                    if (!string.IsNullOrEmpty(id))
                    {
                        existing.Id = id;
                    }

                    JObject fn = tcObj["function"] as JObject;
                    if (fn != null)
                    {
                        string name = (string)fn["name"];
                        if (!string.IsNullOrEmpty(name))
                        {
                            existing.Name += name;
                        }
                        string args = (string)fn["arguments"];
                        if (!string.IsNullOrEmpty(args))
                        {
                            existing.Arguments += args;
                        }
                    }
                }
            }

            if (contentDelta.Length > 0 || reasoningDelta.Length > 0)
            {
                onDelta?.Invoke(new ChatStreamDelta
                {
                    ContentDelta = contentDelta,
                    ReasoningDelta = reasoningDelta
                });
            }
        }

        private static void ParseNonStreamingChatResponse(
            string json,
            StringBuilder contentBuilder,
            StringBuilder reasoningBuilder,
            SortedDictionary<int, ToolCallInfo> toolCallsByIndex,
            ref string finishReason)
        {
            JObject obj = JObject.Parse(json);
            JArray choices = obj["choices"] as JArray;
            if (choices == null || choices.Count == 0)
            {
                return;
            }

            JObject choice = choices[0] as JObject;
            if (choice == null)
            {
                return;
            }

            finishReason = (string)choice["finish_reason"] ?? string.Empty;
            JObject message = choice["message"] as JObject;
            if (message == null)
            {
                return;
            }

            string content = (string)message["content"];
            if (!string.IsNullOrEmpty(content))
            {
                contentBuilder.Append(content);
            }

            string reasoning = (string)message["reasoning_content"] ?? (string)message["reasoning"];
            if (!string.IsNullOrEmpty(reasoning))
            {
                reasoningBuilder.Append(reasoning);
            }

            JArray calls = message["tool_calls"] as JArray;
            if (calls != null)
            {
                for (int i = 0; i < calls.Count; i++)
                {
                    JObject fn = calls[i]["function"] as JObject;
                    toolCallsByIndex[i] = new ToolCallInfo
                    {
                        Id = (string)calls[i]["id"] ?? ("call_" + i),
                        Name = fn == null ? string.Empty : ((string)fn["name"] ?? string.Empty),
                        Arguments = fn == null ? "{}" : ((string)fn["arguments"] ?? "{}")
                    };
                }
            }
        }

        private static void ApplyHeaders(HttpRequestMessage request, string apiKey, string extraHeadersJson)
        {
            if (!string.IsNullOrWhiteSpace(apiKey))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
            }

            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

            if (!string.IsNullOrWhiteSpace(extraHeadersJson))
            {
                try
                {
                    JObject headers = JObject.Parse(extraHeadersJson);
                    foreach (JProperty prop in headers.Properties())
                    {
                        string val = prop.Value == null ? string.Empty : prop.Value.ToString();
                        request.Headers.TryAddWithoutValidation(prop.Name, val);
                    }
                }
                catch (Exception ex)
                {
                    OutputLogger.Warn("LLM", "Ignored invalid ExtraHeadersJson: " + ex.Message);
                }
            }
        }

        private static async Task<string> SafeReadStringAsync(HttpResponseMessage response)
        {
            try
            {
                return await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string Truncate(string value, int maxLen)
        {
            if (string.IsNullOrEmpty(value) || value.Length <= maxLen)
            {
                return value ?? string.Empty;
            }
            return value.Substring(0, maxLen) + "...";
        }
    }
}
