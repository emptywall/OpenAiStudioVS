using System;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.Shell;

namespace OpenAiStudioVS.ToolWindows
{
    [Guid(PackageGuids.ChatToolWindowGuidString)]
    public class ChatToolWindow : ToolWindowPane
    {
        public ChatToolWindowControl Control { get; private set; }

        public ChatToolWindow() : base(null)
        {
            Caption = "OpenAI Studio 对话";
            Control = new ChatToolWindowControl();
            Content = Control;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Control?.Cleanup();
            }
            base.Dispose(disposing);
        }
    }
}
