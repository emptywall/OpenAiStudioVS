using System;
using System.IO;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Task = System.Threading.Tasks.Task;

namespace OpenAiStudioVS.Infrastructure
{
    internal static class OutputLogger
    {
        private static readonly Guid PaneGuid = new Guid("d8f1c3b2-5a47-4e89-91c2-3b7d6e5f4a10");
        private static readonly object FileLock = new object();
        private static readonly string LogFilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "OpenAiStudioVS",
            "plugin.log");

        public static bool EnableFileLog { get; set; } = false;

        public static void Info(string category, string message)
        {
            WriteLine("INFO", category, message);
        }

        public static void Warn(string category, string message)
        {
            WriteLine("WARN", category, message);
        }

        public static void Error(string category, string message, Exception ex = null)
        {
            string full = ex == null ? message : message + " | " + ex.GetType().Name + ": " + ex.Message;
            WriteLine("ERROR", category, full);
        }

        private static void WriteLine(string level, string category, string message)
        {
            string line = string.Format("[{0:HH:mm:ss.fff}] [{1}] [{2}] {3}", DateTime.Now, level, category, message);

            if (EnableFileLog)
            {
                try
                {
                    lock (FileLock)
                    {
                        string dir = Path.GetDirectoryName(LogFilePath);
                        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                        {
                            Directory.CreateDirectory(dir);
                        }
                        RotateLogIfNeededUnsafe();
                        File.AppendAllText(LogFilePath, line + Environment.NewLine);
                    }
                }
                catch
                {
                    // Never allow logging failures to disrupt IDE workflows.
                }
            }

            try
            {
                if (ThreadHelper.JoinableTaskContext != null)
                {
                    _ = WriteToOutputPaneAsync(line);
                }
            }
            catch
            {
                // Ignore if VS services are shutting down or unavailable.
            }
        }

        private static void RotateLogIfNeededUnsafe()
        {
            const long maxBytes = 5 * 1024 * 1024;
            if (!File.Exists(LogFilePath))
            {
                return;
            }

            var info = new FileInfo(LogFilePath);
            if (info.Length <= maxBytes)
            {
                return;
            }

            string oldPath = LogFilePath + ".old";
            if (File.Exists(oldPath))
            {
                File.Delete(oldPath);
            }
            File.Move(LogFilePath, oldPath);
        }

        private static async Task WriteToOutputPaneAsync(string line)
        {
            try
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                IVsOutputWindow outputWindow = Package.GetGlobalService(typeof(SVsOutputWindow)) as IVsOutputWindow;
                if (outputWindow == null)
                {
                    return;
                }

                Guid paneGuid = PaneGuid;
                outputWindow.GetPane(ref paneGuid, out IVsOutputWindowPane pane);
                if (pane == null)
                {
                    outputWindow.CreatePane(ref paneGuid, PackageGuids.ProductName, 1, 1);
                    outputWindow.GetPane(ref paneGuid, out pane);
                }

                if (pane != null)
                {
                    pane.OutputStringThreadSafe(line + Environment.NewLine);
                }
            }
            catch
            {
                // Safe no-op during shutdown.
            }
        }
    }
}
