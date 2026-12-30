using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Microsoft.VisualStudio.ComponentModelHost;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.TextManager.Interop;
using OpenAiStudioVS.Infrastructure;
using Task = System.Threading.Tasks.Task;

namespace OpenAiStudioVS.Services
{
    internal static class EditorService
    {
        public static async Task<string> GetSolutionRootAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            try
            {
                IVsSolution solution = Package.GetGlobalService(typeof(SVsSolution)) as IVsSolution;
                if (solution != null)
                {
                    solution.GetSolutionInfo(out string solutionDir, out string solutionFile, out _);
                    if (!string.IsNullOrWhiteSpace(solutionDir) && Directory.Exists(solutionDir))
                    {
                        return Path.GetFullPath(solutionDir);
                    }
                    if (!string.IsNullOrWhiteSpace(solutionFile))
                    {
                        string dir = Path.GetDirectoryName(solutionFile);
                        if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                        {
                            return Path.GetFullPath(dir);
                        }
                    }
                }

                // Fallback to directory of active document if no solution is open.
                IWpfTextView view = GetActiveWpfTextViewOnUIThread();
                if (view != null && view.TextBuffer.Properties.TryGetProperty(typeof(ITextDocument), out ITextDocument doc))
                {
                    if (!string.IsNullOrWhiteSpace(doc.FilePath))
                    {
                        string dir = Path.GetDirectoryName(doc.FilePath);
                        if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                        {
                            return Path.GetFullPath(dir);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                OutputLogger.Error("Editor", "Failed to determine solution root.", ex);
            }

            return string.Empty;
        }

        public static async Task<ActiveDocumentContext> GetActiveDocumentContextAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            IWpfTextView view = GetActiveWpfTextViewOnUIThread();
            if (view == null)
            {
                return null;
            }

            ITextSnapshot snapshot = view.TextSnapshot;
            string filePath = string.Empty;
            if (view.TextBuffer.Properties.TryGetProperty(typeof(ITextDocument), out ITextDocument doc))
            {
                filePath = doc.FilePath ?? string.Empty;
            }

            string root = await GetSolutionRootAsync();
            string relativePath = !string.IsNullOrEmpty(root) && !string.IsNullOrEmpty(filePath)
                ? GetRelativePath(root, filePath)
                : (string.IsNullOrEmpty(filePath) ? string.Empty : Path.GetFileName(filePath));

            int caretPos = view.Caret.Position.BufferPosition.Position;
            int caretLine = snapshot.GetLineNumberFromPosition(caretPos) + 1;
            SnapshotSpan selection = view.Selection.StreamSelectionSpan.SnapshotSpan;

            return new ActiveDocumentContext
            {
                FilePath = filePath,
                RelativePath = relativePath,
                LanguageName = view.TextBuffer.ContentType == null ? "code" : view.TextBuffer.ContentType.TypeName,
                FullText = snapshot.GetText(),
                SelectedText = view.Selection.IsEmpty ? string.Empty : selection.GetText(),
                SelectionStart = selection.Start.Position,
                SelectionLength = selection.Length,
                CaretPosition = caretPos,
                CaretLine = caretLine
            };
        }

        public static async Task<bool> InsertAtCaretAsync(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            IWpfTextView view = GetActiveWpfTextViewOnUIThread();
            if (view == null)
            {
                return false;
            }

            using (ITextEdit edit = view.TextBuffer.CreateEdit())
            {
                int pos = view.Caret.Position.BufferPosition.Position;
                edit.Insert(pos, text);
                edit.Apply();
            }

            return true;
        }

        public static async Task<bool> ReplaceSelectionAsync(string newText)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            IWpfTextView view = GetActiveWpfTextViewOnUIThread();
            if (view == null)
            {
                return false;
            }

            using (ITextEdit edit = view.TextBuffer.CreateEdit())
            {
                if (!view.Selection.IsEmpty)
                {
                    SnapshotSpan span = view.Selection.StreamSelectionSpan.SnapshotSpan;
                    edit.Replace(span, newText ?? string.Empty);
                }
                else
                {
                    int pos = view.Caret.Position.BufferPosition.Position;
                    edit.Insert(pos, newText ?? string.Empty);
                }
                edit.Apply();
            }

            return true;
        }

        public static async Task<bool> ReplaceSpanAsync(string filePath, int start, int length, string newText)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            IWpfTextView view = FindOpenWpfTextViewOnUIThread(filePath) ?? GetActiveWpfTextViewOnUIThread();
            if (view == null)
            {
                return false;
            }

            ITextSnapshot snapshot = view.TextSnapshot;
            int safeStart = Math.Max(0, Math.Min(start, snapshot.Length));
            int safeLength = Math.Max(0, Math.Min(length, snapshot.Length - safeStart));

            using (ITextEdit edit = view.TextBuffer.CreateEdit())
            {
                edit.Replace(new Span(safeStart, safeLength), newText ?? string.Empty);
                edit.Apply();
            }

            return true;
        }

        public static async Task<string> ReadOpenBufferTextAsync(string fullPath)
        {
            if (string.IsNullOrWhiteSpace(fullPath))
            {
                return null;
            }

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            IWpfTextView view = FindOpenWpfTextViewOnUIThread(fullPath);
            if (view == null)
            {
                return null;
            }

            return view.TextSnapshot.GetText();
        }

        public static async Task<bool> ApplyFileEditAsync(PendingFileEdit pendingEdit)
        {
            if (pendingEdit == null || string.IsNullOrWhiteSpace(pendingEdit.FullPath))
            {
                return false;
            }

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            try
            {
                string dir = Path.GetDirectoryName(pendingEdit.FullPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                // If the document is currently open in VS, apply through ITextBuffer so Ctrl+Z undo works natively.
                IWpfTextView openView = FindOpenWpfTextViewOnUIThread(pendingEdit.FullPath);
                if (openView != null)
                {
                    using (ITextEdit edit = openView.TextBuffer.CreateEdit())
                    {
                        edit.Replace(new Span(0, openView.TextSnapshot.Length), pendingEdit.ProposedContent ?? string.Empty);
                        edit.Apply();
                    }
                    pendingEdit.IsApplied = true;
                    OutputLogger.Info("Edit", "Applied edit to live editor buffer: " + pendingEdit.RelativePath);
                    return true;
                }

                File.WriteAllText(pendingEdit.FullPath, pendingEdit.ProposedContent ?? string.Empty, new UTF8Encoding(false));
                pendingEdit.IsApplied = true;
                OutputLogger.Info("Edit", "Wrote edit to disk: " + pendingEdit.RelativePath);

                try
                {
                    VsShellUtilities.OpenDocument(
                        ServiceProvider.GlobalProvider,
                        pendingEdit.FullPath,
                        Guid.Empty,
                        out _,
                        out _,
                        out _);
                }
                catch
                {
                    // File was already written successfully; ignore open failure.
                }

                return true;
            }
            catch (Exception ex)
            {
                OutputLogger.Error("Edit", "Failed to apply file edit: " + pendingEdit.FullPath, ex);
                return false;
            }
        }

        public static async Task OpenDiffPreviewAsync(string title, string fileName, string originalText, string proposedText)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            try
            {
                IVsDifferenceService diffService = Package.GetGlobalService(typeof(SVsDifferenceService)) as IVsDifferenceService;
                if (diffService == null)
                {
                    OutputLogger.Warn("Diff", "IVsDifferenceService is unavailable.");
                    return;
                }

                string tempDir = Path.Combine(Path.GetTempPath(), "OpenAiStudioVS", "diff");
                Directory.CreateDirectory(tempDir);

                string ext = Path.GetExtension(fileName);
                if (string.IsNullOrEmpty(ext))
                {
                    ext = ".txt";
                }
                string baseName = Path.GetFileNameWithoutExtension(fileName);
                if (string.IsNullOrWhiteSpace(baseName))
                {
                    baseName = "snippet";
                }
                string stamp = Guid.NewGuid().ToString("N").Substring(0, 8);
                string leftPath = Path.Combine(tempDir, baseName + "." + stamp + ".original" + ext);
                string rightPath = Path.Combine(tempDir, baseName + "." + stamp + ".proposed" + ext);

                File.WriteAllText(leftPath, originalText ?? string.Empty, new UTF8Encoding(false));
                File.WriteAllText(rightPath, proposedText ?? string.Empty, new UTF8Encoding(false));

                string caption = string.IsNullOrWhiteSpace(title) ? ("AI Diff: " + fileName) : title;
                _ = diffService.OpenComparisonWindow2(
                    leftPath,
                    rightPath,
                    caption,
                    caption,
                    "原始内容 (" + fileName + ")",
                    "AI 建议修改 (" + fileName + ")",
                    caption,
                    null,
                    0);
            }
            catch (Exception ex)
            {
                OutputLogger.Error("Diff", "Failed to open VS Diff preview.", ex);
            }
        }

        public static string GetRelativePath(string rootDir, string fullPath)
        {
            if (string.IsNullOrWhiteSpace(rootDir) || string.IsNullOrWhiteSpace(fullPath))
            {
                return fullPath ?? string.Empty;
            }

            try
            {
                string rootNormalized = Path.GetFullPath(rootDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    + Path.DirectorySeparatorChar;
                string fullNormalized = Path.GetFullPath(fullPath);

                var rootUri = new Uri(rootNormalized);
                var fileUri = new Uri(fullNormalized);
                if (rootUri.Scheme != fileUri.Scheme)
                {
                    return fullNormalized;
                }

                string relative = Uri.UnescapeDataString(rootUri.MakeRelativeUri(fileUri).ToString());
                return relative.Replace('/', Path.DirectorySeparatorChar);
            }
            catch
            {
                return fullPath;
            }
        }

        internal static IWpfTextView GetActiveWpfTextViewOnUIThread()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            IVsTextManager textManager = Package.GetGlobalService(typeof(SVsTextManager)) as IVsTextManager;
            if (textManager == null)
            {
                return null;
            }

            textManager.GetActiveView(1, null, out IVsTextView activeView);
            if (activeView == null)
            {
                return null;
            }

            IComponentModel componentModel = Package.GetGlobalService(typeof(SComponentModel)) as IComponentModel;
            if (componentModel == null)
            {
                return null;
            }

            IVsEditorAdaptersFactoryService adapters = componentModel.GetService<IVsEditorAdaptersFactoryService>();
            return adapters == null ? null : adapters.GetWpfTextView(activeView);
        }

        private static IWpfTextView FindOpenWpfTextViewOnUIThread(string fullPath)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (string.IsNullOrWhiteSpace(fullPath))
            {
                return null;
            }

            try
            {
                bool isOpen = VsShellUtilities.IsDocumentOpen(
                    ServiceProvider.GlobalProvider,
                    fullPath,
                    Guid.Empty,
                    out _,
                    out _,
                    out IVsWindowFrame windowFrame);

                if (!isOpen || windowFrame == null)
                {
                    return null;
                }

                IVsTextView textView = VsShellUtilities.GetTextView(windowFrame);
                if (textView == null)
                {
                    return null;
                }

                IComponentModel componentModel = Package.GetGlobalService(typeof(SComponentModel)) as IComponentModel;
                if (componentModel == null)
                {
                    return null;
                }

                IVsEditorAdaptersFactoryService adapters = componentModel.GetService<IVsEditorAdaptersFactoryService>();
                return adapters == null ? null : adapters.GetWpfTextView(textView);
            }
            catch
            {
                return null;
            }
        }
    }
}
