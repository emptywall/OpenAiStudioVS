using System.Collections.Generic;

namespace OpenAiStudioVS.Services
{
    public sealed class ToolCallInfo
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Arguments { get; set; } = string.Empty;
    }

    public sealed class ChatMessage
    {
        public string Role { get; set; } = "user";
        public string Content { get; set; } = string.Empty;
        public string ReasoningContent { get; set; } = string.Empty;
        public List<ToolCallInfo> ToolCalls { get; set; } = new List<ToolCallInfo>();
        public string ToolCallId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
    }

    public sealed class ChatStreamDelta
    {
        public string ContentDelta { get; set; } = string.Empty;
        public string ReasoningDelta { get; set; } = string.Empty;
    }

    public sealed class ChatTurnResult
    {
        public string Content { get; set; } = string.Empty;
        public string Reasoning { get; set; } = string.Empty;
        public List<ToolCallInfo> ToolCalls { get; set; } = new List<ToolCallInfo>();
        public string FinishReason { get; set; } = string.Empty;
        public bool SawDone { get; set; }
        public bool StreamTruncated { get; set; }
        public string StreamError { get; set; } = string.Empty;
    }

    public sealed class CompletionRequest
    {
        public string Prefix { get; set; } = string.Empty;
        public string Suffix { get; set; } = string.Empty;
        public string FilePath { get; set; } = string.Empty;
        public string LanguageName { get; set; } = string.Empty;
        public int MaxTokens { get; set; } = 256;
        public int MaxLines { get; set; } = 12;
        public List<string> StopSequences { get; set; } = new List<string>();
    }

    public sealed class ActiveDocumentContext
    {
        public string FilePath { get; set; } = string.Empty;
        public string RelativePath { get; set; } = string.Empty;
        public string LanguageName { get; set; } = string.Empty;
        public string FullText { get; set; } = string.Empty;
        public string SelectedText { get; set; } = string.Empty;
        public int SelectionStart { get; set; }
        public int SelectionLength { get; set; }
        public int CaretPosition { get; set; }
        public int CaretLine { get; set; }
    }

    public sealed class PendingFileEdit
    {
        public string Id { get; set; } = string.Empty;
        public string RelativePath { get; set; } = string.Empty;
        public string FullPath { get; set; } = string.Empty;
        public string OriginalContent { get; set; } = string.Empty;
        public string ProposedContent { get; set; } = string.Empty;
        public string Explanation { get; set; } = string.Empty;
        public bool IsNewFile { get; set; }
        public bool IsApplied { get; set; }
        public bool IsDismissed { get; set; }
    }
}
