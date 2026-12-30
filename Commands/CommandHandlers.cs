using System;
using System.ComponentModel.Design;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text.Editor;
using OpenAiStudioVS.Completion;
using OpenAiStudioVS.Infrastructure;
using OpenAiStudioVS.Services;
using OpenAiStudioVS.Views;
using Task = System.Threading.Tasks.Task;

namespace OpenAiStudioVS.Commands
{
    internal sealed class CommandHandlers
    {
        private readonly OpenAiStudioPackage _package;

        private CommandHandlers(OpenAiStudioPackage package, OleMenuCommandService commandService)
        {
            _package = package ?? throw new ArgumentNullException(nameof(package));
            if (commandService == null)
            {
                throw new ArgumentNullException(nameof(commandService));
            }

            Register(commandService, PackageGuids.CommandShowChatWindow, OnShowChatWindow);
            Register(commandService, PackageGuids.CommandInlineEdit, OnInlineEdit);
            Register(commandService, PackageGuids.CommandExplainCode, OnExplainCode);
            Register(commandService, PackageGuids.CommandTriggerCompletion, OnTriggerCompletion);
            Register(commandService, PackageGuids.CommandOpenSettings, OnOpenSettings);
        }

        public static async Task InitializeAsync(OpenAiStudioPackage package)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(package.DisposalToken);
            OleMenuCommandService commandService = await package.GetServiceAsync(typeof(IMenuCommandService)) as OleMenuCommandService;
            if (commandService != null)
            {
                _ = new CommandHandlers(package, commandService);
            }
        }

        private static void Register(OleMenuCommandService service, int commandId, EventHandler handler)
        {
            var id = new CommandID(PackageGuids.CmdSetGuid, commandId);
            var item = new MenuCommand(handler, id);
            service.AddCommand(item);
        }

        private void OnShowChatWindow(object sender, EventArgs e)
        {
            _ = _package.JoinableTaskFactory.RunAsync(async delegate
            {
                try
                {
                    await _package.ShowChatWindowAsync();
                }
                catch (Exception ex)
                {
                    OutputLogger.Error("Command", "ShowChatWindow failed.", ex);
                }
            });
        }

        private void OnInlineEdit(object sender, EventArgs e)
        {
            _ = _package.JoinableTaskFactory.RunAsync(async delegate
            {
                try
                {
                    ActiveDocumentContext ctx = await EditorService.GetActiveDocumentContextAsync();
                    if (ctx == null)
                    {
                        return;
                    }

                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    var dialog = new InlineEditWindow(ctx);
                    dialog.Show();
                }
                catch (Exception ex)
                {
                    OutputLogger.Error("Command", "InlineEdit failed.", ex);
                }
            });
        }

        private void OnExplainCode(object sender, EventArgs e)
        {
            _ = _package.JoinableTaskFactory.RunAsync(async delegate
            {
                try
                {
                    ActiveDocumentContext ctx = await EditorService.GetActiveDocumentContextAsync();
                    string prompt = ctx != null && !string.IsNullOrWhiteSpace(ctx.SelectedText)
                        ? "请用中文详细解释下面选中的代码逻辑、潜在问题及可优化点："
                        : "请用中文简要总结当前文件的结构、职责以及关键逻辑：";
                    await _package.SendPromptToChatAsync(prompt, ctx);
                }
                catch (Exception ex)
                {
                    OutputLogger.Error("Command", "ExplainCode failed.", ex);
                }
            });
        }

        private void OnTriggerCompletion(object sender, EventArgs e)
        {
            _ = _package.JoinableTaskFactory.RunAsync(async delegate
            {
                try
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    IWpfTextView view = EditorService.GetActiveWpfTextViewOnUIThread();
                    if (view != null && ViewFilter.ShouldAttach(view, "CommandHandlers.OnTriggerCompletion"))
                    {
                        SuggestionSession.GetOrCreate(view).TriggerManual();
                    }
                }
                catch (Exception ex)
                {
                    OutputLogger.Error("Command", "TriggerCompletion failed.", ex);
                }
            });
        }

        private void OnOpenSettings(object sender, EventArgs e)
        {
            _ = _package.JoinableTaskFactory.RunAsync(async delegate
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                var window = new SettingsWindow();
                window.ShowDialog();
            });
        }
    }
}
