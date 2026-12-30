using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Task = System.Threading.Tasks.Task;

namespace OpenAiStudioVS.Infrastructure
{
    internal static class StatusBarHelper
    {
        public static async Task SetAsync(string message)
        {
            try
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                IVsStatusbar statusBar = Package.GetGlobalService(typeof(SVsStatusbar)) as IVsStatusbar;
                if (statusBar == null)
                {
                    return;
                }

                statusBar.IsFrozen(out int frozen);
                if (frozen == 0)
                {
                    statusBar.SetText(message ?? string.Empty);
                }
            }
            catch
            {
                // Ignore status bar errors during teardown.
            }
        }

        public static Task ClearAsync()
        {
            return SetAsync(string.Empty);
        }
    }
}
