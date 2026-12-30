using System;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using OpenAiStudioVS.Commands;
using OpenAiStudioVS.Infrastructure;
using OpenAiStudioVS.Services;
using OpenAiStudioVS.Settings;
using OpenAiStudioVS.ToolWindows;
using Task = System.Threading.Tasks.Task;

namespace OpenAiStudioVS
{
    [PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
    [InstalledProductRegistration(PackageGuids.ProductName, PackageGuids.ProductDescription, PackageGuids.ProductVersion)]
    [Guid(PackageGuids.PackageGuidString)]
    [ProvideMenuResource("Menus.ctmenu", 1)]
    [ProvideToolWindow(typeof(ChatToolWindow), Style = VsDockStyle.Tabbed, Window = ToolWindowGuids80.SolutionExplorer)]
    [ProvideOptionPage(typeof(OptionsPage), "OpenAI Studio", "General", 0, 0, true)]
    [ProvideAutoLoad(VSConstants.UICONTEXT.NoSolution_string, PackageAutoLoadFlags.BackgroundLoad)]
    [ProvideAutoLoad(VSConstants.UICONTEXT.SolutionExists_string, PackageAutoLoadFlags.BackgroundLoad)]
    public sealed class OpenAiStudioPackage : AsyncPackage
    {
        public static OpenAiStudioPackage Instance { get; private set; }

        protected override async Task InitializeAsync(CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
        {
            await base.InitializeAsync(cancellationToken, progress);
            await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

            Instance = this;
            _ = SettingsStore.Instance;

            await CommandHandlers.InitializeAsync(this);
            OutputLogger.Info("Package", "OpenAI Studio initialized (v" + PackageGuids.ProductVersion + ").");
        }

        public async System.Threading.Tasks.Task<ChatToolWindow> ShowChatWindowAsync()
        {
            await JoinableTaskFactory.SwitchToMainThreadAsync();
            ToolWindowPane window = FindToolWindow(typeof(ChatToolWindow), 0, true);
            if (window == null || window.Frame == null)
            {
                throw new NotSupportedException("无法创建 OpenAI Studio 对话窗口。");
            }

            IVsWindowFrame frame = (IVsWindowFrame)window.Frame;
            ErrorHandler.ThrowOnFailure(frame.Show());
            return window as ChatToolWindow;
        }

        public async Task SendPromptToChatAsync(string prompt, ActiveDocumentContext docContext = null)
        {
            ChatToolWindow window = await ShowChatWindowAsync();
            if (window != null && window.Control != null)
            {
                await window.Control.SubmitExternalPromptAsync(prompt, docContext);
            }
        }
    }
}
