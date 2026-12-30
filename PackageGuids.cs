using System;

namespace OpenAiStudioVS
{
    internal static class PackageGuids
    {
        public const string PackageGuidString = "e4b7c2d1-6f38-4a9e-b1c5-9d82a3f4e601";
        public const string CmdSetGuidString = "f5c8d3e2-7a49-4b0f-c2d6-ae93b405f702";
        public const string ChatToolWindowGuidString = "a6d9e4f3-8b5a-4c10-93e7-bf04c516a803";
        public const string OptionsPageGuidString = "b7e0f5a4-9c6b-4d21-84f8-c015d627b904";
        public const string ImageGuidString = "c9a2b8d6-be8d-4f43-a61a-e237f849db06";
        public const string TextEditorFactoryGuidString = "8B382828-6202-11D1-8870-0000F87579D2";

        public static readonly Guid PackageGuid = new Guid(PackageGuidString);
        public static readonly Guid CmdSetGuid = new Guid(CmdSetGuidString);
        public static readonly Guid ChatToolWindowGuid = new Guid(ChatToolWindowGuidString);
        public static readonly Guid OptionsPageGuid = new Guid(OptionsPageGuidString);
        public static readonly Guid ImageGuid = new Guid(ImageGuidString);

        public const int CommandShowChatWindow = 0x0100;
        public const int CommandInlineEdit = 0x0101;
        public const int CommandExplainCode = 0x0102;
        public const int CommandTriggerCompletion = 0x0103;
        public const int CommandOpenSettings = 0x0104;

        public const int GroupEditorContextMenu = 0x1020;
        public const int GroupToolsMenu = 0x1021;

        public const string ProductName = "OpenAI Studio";
        public const string ProductVersion = "1.0.10";
        public const string ProductDescription = "OpenAI-compatible AI Chat, Agent, Inline Edit, and Multi-line FIM Code Completion for Visual Studio 2026 / 2022.";
    }
}
