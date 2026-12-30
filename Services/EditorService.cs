using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Microsoft.VisualStudio;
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
            ITextBuffer buffer = FindOpenTextBufferOnUIThread(filePath);
            if (buffer == null)
            {
                IWpfTextView activeView = GetActiveWpfTextViewOnUIThread();
                if (activeView != null)
                {
                    buffer = activeView.TextDataModel?.DocumentBuffer ?? activeView.TextBuffer;
                }
            }
            if (buffer == null)
            {
                return false;
            }

            ITextSnapshot snapshot = buffer.CurrentSnapshot;
            int safeStart = Math.Max(0, Math.Min(start, snapshot.Length));
            int safeLength = Math.Max(0, Math.Min(length, snapshot.Length - safeStart));

            using (ITextEdit edit = buffer.CreateEdit())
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
            ITextBuffer buffer = FindOpenTextBufferOnUIThread(fullPath);
            return buffer == null ? null : buffer.CurrentSnapshot.GetText();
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
                string fullPath = Path.GetFullPath(pendingEdit.FullPath);
                string dir = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                // Prefer editing the live RDT/editor ITextBuffer so VS never pops "modified outside source editor"
                // and native Ctrl+Z undo works seamlessly (including background/lazy tabs and split views).
                ITextBuffer openBuffer = FindOpenTextBufferOnUIThread(fullPath);
                if (openBuffer != null)
                {
                    using (ITextEdit edit = openBuffer.CreateEdit())
                    {
                        edit.Replace(new Span(0, openBuffer.CurrentSnapshot.Length), pendingEdit.ProposedContent ?? string.Empty);
                        edit.Apply();
                    }
                    pendingEdit.IsApplied = true;
                    OutputLogger.Info("Edit", "Applied edit to live editor buffer: " + pendingEdit.RelativePath);
                    return true;
                }

                WriteFileSilentlyOnUIThread(fullPath, pendingEdit.ProposedContent ?? string.Empty);
                pendingEdit.IsApplied = true;
                OutputLogger.Info("Edit", "Wrote edit silently to disk: " + pendingEdit.RelativePath);

                try
                {
                    VsShellUtilities.OpenDocument(
                        ServiceProvider.GlobalProvider,
                        fullPath,
                        VSConstants.LOGVIEWID_TextView,
                        out _,
                        out _,
                        out _);
                }
                catch
                {
                    try
                    {
                        VsShellUtilities.OpenDocument(
                            ServiceProvider.GlobalProvider,
                            fullPath,
                            Guid.Empty,
                            out _,
                            out _,
                            out _);
                    }
                    catch
                    {
                        // File was already written successfully; ignore open failure.
                    }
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
                CleanupStaleDiffTempFiles(tempDir);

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

        public static async Task<List<VsErrorItemInfo>> GetErrorListItemsAsync(int maxItems = 50, bool includeWarnings = true)
        {
            var results = new List<VsErrorItemInfo>();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            try
            {
                EnvDTE80.DTE2 dte = Package.GetGlobalService(typeof(Microsoft.VisualStudio.Shell.Interop.SDTE)) as EnvDTE80.DTE2;
                if (dte == null || dte.ToolWindows == null || dte.ToolWindows.ErrorList == null)
                {
                    return results;
                }

                EnvDTE80.ErrorItems items = dte.ToolWindows.ErrorList.ErrorItems;
                if (items == null || items.Count <= 0)
                {
                    return results;
                }

                string root = await GetSolutionRootAsync();
                int total = items.Count;
                for (int i = 1; i <= total; i++)
                {
                    EnvDTE80.ErrorItem item = items.Item(i);
                    if (item == null)
                    {
                        continue;
                    }

                    string severity;
                    if (item.ErrorLevel == EnvDTE80.vsBuildErrorLevel.vsBuildErrorLevelHigh)
                    {
                        severity = "Error";
                    }
                    else if (item.ErrorLevel == EnvDTE80.vsBuildErrorLevel.vsBuildErrorLevelMedium)
                    {
                        if (!includeWarnings)
                        {
                            continue;
                        }
                        severity = "Warning";
                    }
                    else
                    {
                        if (!includeWarnings)
                        {
                            continue;
                        }
                        severity = "Message";
                    }

                    string filePath = item.FileName ?? string.Empty;
                    string relPath = !string.IsNullOrEmpty(root) && !string.IsNullOrEmpty(filePath)
                        ? GetRelativePath(root, filePath)
                        : (string.IsNullOrEmpty(filePath) ? string.Empty : Path.GetFileName(filePath));

                    results.Add(new VsErrorItemInfo
                    {
                        Severity = severity,
                        FilePath = filePath,
                        RelativePath = relPath,
                        Line = item.Line,
                        Column = item.Column,
                        Project = item.Project ?? string.Empty,
                        Description = item.Description ?? string.Empty
                    });
                }

                results.Sort((a, b) => GetSeverityRank(a.Severity).CompareTo(GetSeverityRank(b.Severity)));
                int cap = Math.Max(1, Math.Min(200, maxItems));
                if (results.Count > cap)
                {
                    results.RemoveRange(cap, results.Count - cap);
                }
            }
            catch (Exception ex)
            {
                OutputLogger.Error("ErrorList", "Failed to read Visual Studio Error List.", ex);
            }

            return results;
        }

        public static string FormatErrorItems(IList<VsErrorItemInfo> items)
        {
            if (items == null || items.Count == 0)
            {
                return string.Empty;
            }

            var sb = new StringBuilder();
            sb.AppendLine("Visual Studio 错误列表（共 " + items.Count + " 项）：");
            for (int i = 0; i < items.Count; i++)
            {
                VsErrorItemInfo item = items[i];
                if (item == null)
                {
                    continue;
                }

                string loc = string.IsNullOrWhiteSpace(item.RelativePath)
                    ? string.Empty
                    : (item.RelativePath.Replace('\\', '/') + (item.Line > 0 ? ("(" + item.Line + (item.Column > 0 ? ("," + item.Column) : string.Empty) + ")") : string.Empty) + ": ");
                string proj = string.IsNullOrWhiteSpace(item.Project) ? string.Empty : ("{" + item.Project + "} ");
                sb.AppendLine("- [" + item.Severity + "] " + proj + loc + item.Description);
            }
            sb.AppendLine();
            return sb.ToString();
        }

        public static async Task<bool> OpenFileAtLineAsync(string fullPath, int oneBasedLine)
        {
            if (string.IsNullOrWhiteSpace(fullPath) || !File.Exists(fullPath))
            {
                return false;
            }

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            try
            {
                VsShellUtilities.OpenDocument(
                    ServiceProvider.GlobalProvider,
                    fullPath,
                    Guid.Empty,
                    out _,
                    out _,
                    out IVsWindowFrame windowFrame);

                if (windowFrame == null)
                {
                    return false;
                }

                ErrorHandler.ThrowOnFailure(windowFrame.Show());
                if (oneBasedLine > 0)
                {
                    IVsTextView textView = VsShellUtilities.GetTextView(windowFrame);
                    if (textView != null)
                    {
                        int lineIndex = Math.Max(0, oneBasedLine - 1);
                        textView.SetCaretPos(lineIndex, 0);
                        textView.CenterLines(lineIndex, 1);
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                OutputLogger.Error("Editor", "Failed to open file at line: " + fullPath, ex);
                return false;
            }
        }

        public static bool OpenVsKeyboardOptionsOnUIThread()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                EnvDTE.DTE dte = Package.GetGlobalService(typeof(Microsoft.VisualStudio.Shell.Interop.SDTE)) as EnvDTE.DTE;
                if (dte != null)
                {
                    dte.ExecuteCommand("Tools.CustomizeKeyboard", string.Empty);
                    return true;
                }
            }
            catch (Exception ex)
            {
                OutputLogger.Warn("Shortcuts", "Tools.CustomizeKeyboard failed, falling back to ToolsOptions: " + ex.Message);
            }

            try
            {
                IVsUIShell uiShell = Package.GetGlobalService(typeof(SVsUIShell)) as IVsUIShell;
                if (uiShell != null)
                {
                    Guid cmdGroup = VSConstants.GUID_VSStandardCommandSet97;
                    object pvaIn = null;
                    int hr = uiShell.PostExecCommand(ref cmdGroup, (uint)VSConstants.VSStd97CmdID.ToolsOptions, 0, ref pvaIn);
                    return ErrorHandler.Succeeded(hr);
                }
            }
            catch (Exception ex)
            {
                OutputLogger.Error("Shortcuts", "Failed to open Visual Studio Options dialog.", ex);
            }

            return false;
        }

        private static int GetSeverityRank(string severity)
        {
            if (string.Equals(severity, "Error", StringComparison.OrdinalIgnoreCase))
            {
                return 0;
            }
            if (string.Equals(severity, "Warning", StringComparison.OrdinalIgnoreCase))
            {
                return 1;
            }
            return 2;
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

        private static void CleanupStaleDiffTempFiles(string tempDir)
        {
            try
            {
                DateTime cutoffUtc = DateTime.UtcNow.AddHours(-24);
                foreach (string file in Directory.GetFiles(tempDir))
                {
                    try
                    {
                        if (File.GetLastWriteTimeUtc(file) < cutoffUtc)
                        {
                            File.Delete(file);
                        }
                    }
                    catch
                    {
                        // Skip files currently locked by an open VS Diff window.
                    }
                }
            }
            catch
            {
                // Best-effort cleanup only.
            }
        }

        private static void WriteFileSilentlyOnUIThread(string fullPath, string content)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            bool hasBom = HasUtf8Bom(fullPath);
            Encoding encoding = new UTF8Encoding(hasBom);
            IVsFileChangeEx fileChange = Package.GetGlobalService(typeof(SVsFileChangeEx)) as IVsFileChangeEx;
            bool ignored = false;

            try
            {
                if (fileChange != null)
                {
                    try
                    {
                        fileChange.IgnoreFile(0, fullPath, 1);
                        ignored = true;
                    }
                    catch
                    {
                        // Proceed with write even if file change suppression is unavailable.
                    }
                }

                File.WriteAllText(fullPath, content ?? string.Empty, encoding);
            }
            finally
            {
                if (ignored && fileChange != null)
                {
                    try { fileChange.SyncFile(fullPath); } catch { }
                    try { fileChange.IgnoreFile(0, fullPath, 0); } catch { }
                }
            }
        }

        private static bool HasUtf8Bom(string fullPath)
        {
            try
            {
                if (!File.Exists(fullPath))
                {
                    return false;
                }

                using (FileStream fs = File.OpenRead(fullPath))
                {
                    if (fs.Length < 3)
                    {
                        return false;
                    }
                    int b0 = fs.ReadByte();
                    int b1 = fs.ReadByte();
                    int b2 = fs.ReadByte();
                    return b0 == 0xEF && b1 == 0xBB && b2 == 0xBF;
                }
            }
            catch
            {
                return false;
            }
        }

        private static ITextBuffer FindOpenTextBufferOnUIThread(string fullPath)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (string.IsNullOrWhiteSpace(fullPath))
            {
                return null;
            }

            string normalizedPath;
            try
            {
                normalizedPath = Path.GetFullPath(fullPath);
            }
            catch
            {
                normalizedPath = fullPath;
            }

            IComponentModel componentModel = Package.GetGlobalService(typeof(SComponentModel)) as IComponentModel;
            IVsEditorAdaptersFactoryService adapters = componentModel == null ? null : componentModel.GetService<IVsEditorAdaptersFactoryService>();
            if (adapters == null)
            {
                return null;
            }

            // Strategy A: Running Document Table (catches active, background/lazy, split, and XAML/code tabs).
            try
            {
                IVsRunningDocumentTable rdt = Package.GetGlobalService(typeof(SVsRunningDocumentTable)) as IVsRunningDocumentTable;
                if (rdt != null)
                {
                    IntPtr pUnkDocData = IntPtr.Zero;
                    try
                    {
                        int hr = rdt.FindAndLockDocument(
                            (uint)_VSRDTFLAGS.RDT_NoLock,
                            normalizedPath,
                            out _,
                            out _,
                            out pUnkDocData,
                            out _);

                        if (ErrorHandler.Succeeded(hr) && pUnkDocData != IntPtr.Zero)
                        {
                            object docData = Marshal.GetObjectForIUnknown(pUnkDocData);
                            IVsTextBuffer vsBuffer = docData as IVsTextBuffer;
                            if (vsBuffer == null && docData is IVsTextBufferProvider provider)
                            {
                                if (ErrorHandler.Succeeded(provider.GetTextBuffer(out IVsTextLines lines)))
                                {
                                    vsBuffer = lines;
                                }
                            }

                            if (vsBuffer != null)
                            {
                                ITextBuffer docBuffer = adapters.GetDocumentBuffer(vsBuffer) ?? adapters.GetDataBuffer(vsBuffer);
                                if (docBuffer != null)
                                {
                                    return docBuffer;
                                }
                            }
                        }
                    }
                    finally
                    {
                        if (pUnkDocData != IntPtr.Zero)
                        {
                            Marshal.Release(pUnkDocData);
                        }
                    }
                }
            }
            catch
            {
                // Fall through to multi-view IsDocumentOpen lookup.
            }

            // Strategy B: VsShellUtilities.IsDocumentOpen across logical views.
            Guid[] logicalViews = new[]
            {
                VSConstants.LOGVIEWID_TextView,
                VSConstants.LOGVIEWID_Code,
                Guid.Empty
            };

            for (int i = 0; i < logicalViews.Length; i++)
            {
                try
                {
                    bool isOpen = VsShellUtilities.IsDocumentOpen(
                        ServiceProvider.GlobalProvider,
                        normalizedPath,
                        logicalViews[i],
                        out _,
                        out _,
                        out IVsWindowFrame windowFrame);

                    if (!isOpen || windowFrame == null)
                    {
                        continue;
                    }

                    IVsTextView textView = VsShellUtilities.GetTextView(windowFrame);
                    if (textView != null)
                    {
                        IWpfTextView wpfView = adapters.GetWpfTextView(textView);
                        if (wpfView != null)
                        {
                            return wpfView.TextDataModel?.DocumentBuffer ?? wpfView.TextBuffer;
                        }
                    }

                    if (ErrorHandler.Succeeded(windowFrame.GetProperty((int)__VSFPROPID.VSFPROPID_DocView, out object docView)) &&
                        docView is IVsCodeWindow codeWin &&
                        ErrorHandler.Succeeded(codeWin.GetBuffer(out IVsTextLines codeLines)) &&
                        codeLines != null)
                    {
                        ITextBuffer codeBuffer = adapters.GetDocumentBuffer(codeLines) ?? adapters.GetDataBuffer(codeLines);
                        if (codeBuffer != null)
                        {
                            return codeBuffer;
                        }
                    }
                }
                catch
                {
                    // Continue trying remaining logical views.
                }
            }

            return null;
        }
    }
}
