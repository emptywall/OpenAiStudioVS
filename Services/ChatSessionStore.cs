using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using OpenAiStudioVS.Infrastructure;

namespace OpenAiStudioVS.Services
{
    public sealed class ChatSessionStore
    {
        private const string StateFileName = "state.json";
        private static readonly object Gate = new object();
        private static ChatSessionStore _instance;

        private readonly string _sessionsDir;
        private readonly string _stateFilePath;

        private sealed class SessionState
        {
            public string LastActiveSessionId { get; set; } = string.Empty;
        }

        private ChatSessionStore()
        {
            _sessionsDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "OpenAiStudioVS",
                "sessions");
            _stateFilePath = Path.Combine(_sessionsDir, StateFileName);
            EnsureDirectory();
        }

        public static ChatSessionStore Instance
        {
            get
            {
                lock (Gate)
                {
                    if (_instance == null)
                    {
                        _instance = new ChatSessionStore();
                    }
                    return _instance;
                }
            }
        }

        public string SessionsDirectory
        {
            get { return _sessionsDir; }
        }

        public static string NormalizeSolutionKey(string solutionRoot)
        {
            if (string.IsNullOrWhiteSpace(solutionRoot))
            {
                return "(global)";
            }

            try
            {
                return Path.GetFullPath(solutionRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch
            {
                return solutionRoot.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
        }

        public ChatSessionRecord CreateNewSession(string solutionKey, string mode, string profileId)
        {
            DateTime now = DateTime.UtcNow;
            return new ChatSessionRecord
            {
                Id = Guid.NewGuid().ToString("N"),
                Title = "新会话",
                SolutionKey = string.IsNullOrWhiteSpace(solutionKey) ? "(global)" : solutionKey,
                Mode = string.Equals(mode, "agent", StringComparison.OrdinalIgnoreCase) ? "agent" : "chat",
                ProfileId = profileId ?? string.Empty,
                CreatedAtUtc = now,
                UpdatedAtUtc = now,
                Messages = new List<ChatMessage>()
            };
        }

        public void SaveSession(ChatSessionRecord session)
        {
            if (session == null || !IsValidSessionId(session.Id))
            {
                return;
            }

            if (session.Messages == null)
            {
                session.Messages = new List<ChatMessage>();
            }

            if (string.IsNullOrWhiteSpace(session.Title) || string.Equals(session.Title, "新会话", StringComparison.Ordinal))
            {
                string derived = DeriveTitleFromMessages(session.Messages);
                if (!string.IsNullOrEmpty(derived))
                {
                    session.Title = derived;
                }
            }

            session.UpdatedAtUtc = DateTime.UtcNow;

            lock (Gate)
            {
                try
                {
                    EnsureDirectory();
                    string path = GetSessionPath(session.Id);
                    string json = JsonConvert.SerializeObject(session, Formatting.Indented);
                    File.WriteAllText(path, json, new UTF8Encoding(false));
                    WriteLastActiveIdUnsafe(session.Id);
                }
                catch (Exception ex)
                {
                    OutputLogger.Error("Sessions", "Failed to save session " + session.Id, ex);
                }
            }
        }

        public ChatSessionRecord LoadSession(string sessionId)
        {
            if (!IsValidSessionId(sessionId))
            {
                return null;
            }

            lock (Gate)
            {
                try
                {
                    string path = GetSessionPath(sessionId);
                    if (!File.Exists(path))
                    {
                        return null;
                    }

                    string json = File.ReadAllText(path, Encoding.UTF8);
                    ChatSessionRecord record = JsonConvert.DeserializeObject<ChatSessionRecord>(json);
                    if (record == null)
                    {
                        return null;
                    }
                    if (record.Messages == null)
                    {
                        record.Messages = new List<ChatMessage>();
                    }
                    return record;
                }
                catch (Exception ex)
                {
                    OutputLogger.Error("Sessions", "Failed to load session " + sessionId, ex);
                    return null;
                }
            }
        }

        public List<ChatSessionSummary> ListSessions(string solutionKeyFilter = null, string searchQuery = null)
        {
            var list = new List<ChatSessionSummary>();
            string query = (searchQuery ?? string.Empty).Trim();
            bool filterSolution = !string.IsNullOrWhiteSpace(solutionKeyFilter);

            lock (Gate)
            {
                try
                {
                    EnsureDirectory();
                    foreach (string file in Directory.GetFiles(_sessionsDir, "*.json"))
                    {
                        string fileName = Path.GetFileName(file);
                        if (string.Equals(fileName, StateFileName, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        try
                        {
                            string json = File.ReadAllText(file, Encoding.UTF8);
                            ChatSessionRecord rec = JsonConvert.DeserializeObject<ChatSessionRecord>(json);
                            if (rec == null || !IsValidSessionId(rec.Id))
                            {
                                continue;
                            }

                            if (filterSolution &&
                                !string.Equals(rec.SolutionKey, solutionKeyFilter, StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }

                            if (query.Length > 0 &&
                                (rec.Title ?? string.Empty).IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0)
                            {
                                continue;
                            }

                            list.Add(new ChatSessionSummary
                            {
                                Id = rec.Id,
                                Title = string.IsNullOrWhiteSpace(rec.Title) ? "新会话" : rec.Title,
                                SolutionKey = string.IsNullOrWhiteSpace(rec.SolutionKey) ? "(global)" : rec.SolutionKey,
                                Mode = string.IsNullOrWhiteSpace(rec.Mode) ? "chat" : rec.Mode,
                                UpdatedAtUtc = rec.UpdatedAtUtc,
                                MessageCount = rec.Messages == null ? 0 : rec.Messages.Count
                            });
                        }
                        catch
                        {
                            // Skip malformed session file rather than breaking history view.
                        }
                    }
                }
                catch (Exception ex)
                {
                    OutputLogger.Error("Sessions", "Failed to list sessions.", ex);
                }
            }

            list.Sort((a, b) => b.UpdatedAtUtc.CompareTo(a.UpdatedAtUtc));
            return list;
        }

        public bool RenameSession(string sessionId, string newTitle)
        {
            if (!IsValidSessionId(sessionId) || string.IsNullOrWhiteSpace(newTitle))
            {
                return false;
            }

            ChatSessionRecord rec = LoadSession(sessionId);
            if (rec == null)
            {
                return false;
            }

            rec.Title = newTitle.Trim();
            SaveSession(rec);
            return true;
        }

        public bool DeleteSession(string sessionId)
        {
            if (!IsValidSessionId(sessionId))
            {
                return false;
            }

            lock (Gate)
            {
                try
                {
                    string path = GetSessionPath(sessionId);
                    if (File.Exists(path))
                    {
                        File.Delete(path);
                    }

                    string lastId = ReadLastActiveIdUnsafe();
                    if (string.Equals(lastId, sessionId, StringComparison.OrdinalIgnoreCase))
                    {
                        WriteLastActiveIdUnsafe(string.Empty);
                    }
                    return true;
                }
                catch (Exception ex)
                {
                    OutputLogger.Error("Sessions", "Failed to delete session " + sessionId, ex);
                    return false;
                }
            }
        }

        public string GetLastActiveSessionId()
        {
            lock (Gate)
            {
                return ReadLastActiveIdUnsafe();
            }
        }

        public void SetLastActiveSessionId(string sessionId)
        {
            lock (Gate)
            {
                WriteLastActiveIdUnsafe(sessionId ?? string.Empty);
            }
        }

        public static string ExportToMarkdown(ChatSessionRecord session)
        {
            if (session == null)
            {
                return string.Empty;
            }

            string title = string.IsNullOrWhiteSpace(session.Title) ? "新会话" : session.Title.Trim();
            string modeLabel = string.Equals(session.Mode, "agent", StringComparison.OrdinalIgnoreCase)
                ? "智能体 (Agent)"
                : "对话 (Chat)";
            int msgCount = session.Messages == null ? 0 : session.Messages.Count;

            var sb = new StringBuilder();
            sb.AppendLine("# " + title);
            sb.AppendLine();
            sb.AppendLine("| 属性 | 值 |");
            sb.AppendLine("| --- | --- |");
            sb.AppendLine("| 创建时间 | " + session.CreatedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") + " |");
            sb.AppendLine("| 更新时间 | " + session.UpdatedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") + " |");
            sb.AppendLine("| 工作区 | `" + (string.IsNullOrWhiteSpace(session.SolutionKey) ? "(global)" : session.SolutionKey) + "` |");
            sb.AppendLine("| 模式 | " + modeLabel + " |");
            sb.AppendLine("| 消息数 | " + msgCount + " |");
            sb.AppendLine();
            sb.AppendLine("---");
            sb.AppendLine();

            if (session.Messages == null || session.Messages.Count == 0)
            {
                sb.AppendLine("*(当前会话暂无消息)*");
                return sb.ToString();
            }

            for (int i = 0; i < session.Messages.Count; i++)
            {
                ChatMessage msg = session.Messages[i];
                if (msg == null)
                {
                    continue;
                }

                if (string.Equals(msg.Role, "user", StringComparison.OrdinalIgnoreCase))
                {
                    sb.AppendLine("## 用户");
                    sb.AppendLine();
                    if (!string.IsNullOrWhiteSpace(msg.ContextBadge))
                    {
                        sb.AppendLine("> 上下文：" + msg.ContextBadge);
                        sb.AppendLine();
                    }
                    string text = string.IsNullOrWhiteSpace(msg.DisplayText) ? msg.Content : msg.DisplayText;
                    sb.AppendLine(text ?? string.Empty);
                    sb.AppendLine();
                }
                else if (string.Equals(msg.Role, "assistant", StringComparison.OrdinalIgnoreCase))
                {
                    string model = string.IsNullOrWhiteSpace(msg.ModelName) ? "AI" : msg.ModelName;
                    sb.AppendLine("## AI (" + model + ")");
                    sb.AppendLine();
                    if (!string.IsNullOrWhiteSpace(msg.ReasoningContent))
                    {
                        sb.AppendLine("<details><summary>思考过程</summary>");
                        sb.AppendLine();
                        sb.AppendLine(msg.ReasoningContent.TrimEnd());
                        sb.AppendLine();
                        sb.AppendLine("</details>");
                        sb.AppendLine();
                    }
                    if (!string.IsNullOrEmpty(msg.Content))
                    {
                        sb.AppendLine(msg.Content.TrimEnd());
                        sb.AppendLine();
                    }
                    else if (msg.ToolCalls != null && msg.ToolCalls.Count > 0)
                    {
                        sb.AppendLine("*(发起了 " + msg.ToolCalls.Count + " 次工具调用)*");
                        sb.AppendLine();
                    }
                }
                else if (string.Equals(msg.Role, "tool", StringComparison.OrdinalIgnoreCase))
                {
                    string toolName = string.IsNullOrWhiteSpace(msg.Name) ? "tool" : msg.Name;
                    sb.AppendLine("<details><summary>工具调用: " + toolName + "</summary>");
                    sb.AppendLine();
                    sb.AppendLine("```json");
                    sb.AppendLine((msg.Content ?? string.Empty).TrimEnd());
                    sb.AppendLine("```");
                    sb.AppendLine();
                    sb.AppendLine("</details>");
                    sb.AppendLine();
                }
            }

            return sb.ToString();
        }

        public static string BuildSafeMarkdownFileName(string title)
        {
            string raw = string.IsNullOrWhiteSpace(title) ? "chat-session" : title.Trim();
            char[] invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(raw.Length);
            for (int i = 0; i < raw.Length && sb.Length < 50; i++)
            {
                char c = raw[i];
                bool isInvalid = c == '\r' || c == '\n';
                if (!isInvalid)
                {
                    for (int j = 0; j < invalid.Length; j++)
                    {
                        if (invalid[j] == c)
                        {
                            isInvalid = true;
                            break;
                        }
                    }
                }
                sb.Append(isInvalid ? '_' : c);
            }

            string safe = sb.ToString().Trim(' ', '.', '_');
            if (string.IsNullOrEmpty(safe))
            {
                safe = "chat-session";
            }

            return safe + "-" + DateTime.Now.ToString("yyyyMMdd-HHmm") + ".md";
        }

        public static int EstimateTokens(IList<ChatMessage> messages)
        {
            if (messages == null || messages.Count == 0)
            {
                return 0;
            }

            int total = 0;
            for (int i = 0; i < messages.Count; i++)
            {
                ChatMessage msg = messages[i];
                if (msg == null)
                {
                    continue;
                }

                total += 6;
                total += EstimateStringTokens(msg.Content);
                total += EstimateStringTokens(msg.ReasoningContent);
            }

            return total;
        }

        private static int EstimateStringTokens(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return 0;
            }

            int ascii = 0;
            int nonAscii = 0;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] < 128)
                {
                    ascii++;
                }
                else
                {
                    nonAscii++;
                }
            }

            return (ascii / 4) + ((nonAscii * 2) / 3);
        }

        private string ReadLastActiveIdUnsafe()
        {
            try
            {
                if (!File.Exists(_stateFilePath))
                {
                    return string.Empty;
                }
                string json = File.ReadAllText(_stateFilePath, Encoding.UTF8);
                SessionState state = JsonConvert.DeserializeObject<SessionState>(json);
                return state == null ? string.Empty : (state.LastActiveSessionId ?? string.Empty);
            }
            catch
            {
                return string.Empty;
            }
        }

        private void WriteLastActiveIdUnsafe(string sessionId)
        {
            try
            {
                EnsureDirectory();
                var state = new SessionState { LastActiveSessionId = sessionId ?? string.Empty };
                File.WriteAllText(_stateFilePath, JsonConvert.SerializeObject(state, Formatting.Indented), new UTF8Encoding(false));
            }
            catch
            {
                // Non-fatal.
            }
        }

        private void EnsureDirectory()
        {
            if (!Directory.Exists(_sessionsDir))
            {
                Directory.CreateDirectory(_sessionsDir);
            }
        }

        private string GetSessionPath(string sessionId)
        {
            return Path.Combine(_sessionsDir, sessionId + ".json");
        }

        private static bool IsValidSessionId(string sessionId)
        {
            if (string.IsNullOrWhiteSpace(sessionId) || sessionId.Length > 80)
            {
                return false;
            }

            for (int i = 0; i < sessionId.Length; i++)
            {
                char c = sessionId[i];
                if (!char.IsLetterOrDigit(c) && c != '-' && c != '_')
                {
                    return false;
                }
            }
            return true;
        }

        private static string DeriveTitleFromMessages(IList<ChatMessage> messages)
        {
            if (messages == null)
            {
                return string.Empty;
            }

            for (int i = 0; i < messages.Count; i++)
            {
                ChatMessage msg = messages[i];
                if (msg != null && string.Equals(msg.Role, "user", StringComparison.OrdinalIgnoreCase))
                {
                    string raw = string.IsNullOrWhiteSpace(msg.DisplayText) ? msg.Content : msg.DisplayText;
                    if (string.IsNullOrWhiteSpace(raw))
                    {
                        continue;
                    }

                    string singleLine = raw.Replace("\r", " ").Replace("\n", " ").Trim();
                    while (singleLine.IndexOf("  ", StringComparison.Ordinal) >= 0)
                    {
                        singleLine = singleLine.Replace("  ", " ");
                    }

                    return singleLine.Length > 28 ? singleLine.Substring(0, 28) + "..." : singleLine;
                }
            }

            return string.Empty;
        }
    }
}
