using System;
using System.Windows.Input;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.OLE.Interop;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text.Editor;
using OpenAiStudioVS.Infrastructure;
using OpenAiStudioVS.Settings;

namespace OpenAiStudioVS.Completion
{
    internal sealed class CommandFilter : IOleCommandTarget
    {
        public IOleCommandTarget Next { get; set; }
        private readonly IWpfTextView _view;
        private bool? _attached;

        public CommandFilter(IWpfTextView view)
        {
            _view = view;
        }

        public int QueryStatus(ref Guid pguidCmdGroup, uint cCmds, OLECMD[] prgCmds, IntPtr pCmdText)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (Next != null)
            {
                return Next.QueryStatus(ref pguidCmdGroup, cCmds, prgCmds, pCmdText);
            }

            return (int)Constants.OLECMDERR_E_NOTSUPPORTED;
        }

        public int Exec(ref Guid pguidCmdGroup, uint nCmdID, uint nCmdexecopt, IntPtr pvaIn, IntPtr pvaOut)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                if (_attached == null)
                {
                    _attached = ViewFilter.ShouldAttach(_view, "CommandFilter.Exec");
                }

                if (_attached.Value && pguidCmdGroup == VSConstants.VSStd2K)
                {
                    SuggestionSession session = SuggestionSession.GetOrCreate(_view);
                    if (session.HasActiveSuggestion)
                    {
                        ShortcutSettings shortcuts = SettingsStore.Instance.Current.Shortcuts;
                        bool allowTab = shortcuts == null || shortcuts.EnableTabAcceptCompletion;
                        bool allowWord = shortcuts == null || shortcuts.EnableWordAcceptCompletion;

                        var cmdId = (VSConstants.VSStd2KCmdID)nCmdID;
                        if (allowTab && (cmdId == VSConstants.VSStd2KCmdID.TAB || cmdId == VSConstants.VSStd2KCmdID.BACKTAB))
                        {
                            if (session.AcceptSuggestion())
                            {
                                return VSConstants.S_OK;
                            }
                        }
                        else if (cmdId == VSConstants.VSStd2KCmdID.CANCEL)
                        {
                            session.DismissSuggestion("esc pressed");
                            return VSConstants.S_OK;
                        }
                        else if (allowWord &&
                                 (cmdId == VSConstants.VSStd2KCmdID.WORDNEXT ||
                                  (cmdId == VSConstants.VSStd2KCmdID.RIGHT && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)))
                        {
                            if (session.AcceptNextWord())
                            {
                                return VSConstants.S_OK;
                            }
                        }
                        else if (cmdId == VSConstants.VSStd2KCmdID.RETURN)
                        {
                            session.DismissSuggestion("return pressed");
                            // Let Enter proceed to editor normally.
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                OutputLogger.Error("CommandFilter", "Error handling editor command.", ex);
            }

            if (Next != null)
            {
                return Next.Exec(ref pguidCmdGroup, nCmdID, nCmdexecopt, pvaIn, pvaOut);
            }

            return (int)Constants.OLECMDERR_E_NOTSUPPORTED;
        }
    }
}
