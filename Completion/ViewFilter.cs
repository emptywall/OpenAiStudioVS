using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using OpenAiStudioVS.Infrastructure;

namespace OpenAiStudioVS.Completion
{
    internal static class ViewFilter
    {
        public static bool ShouldAttach(IWpfTextView view, string site)
        {
            if (view == null || view.IsClosed)
            {
                return false;
            }

            bool hasDoc = view.TextBuffer.Properties.TryGetProperty(typeof(ITextDocument), out ITextDocument _);
            bool hasDocRole = view.Roles.Contains(PredefinedTextViewRoles.Document);
            bool hasPrimary = view.Roles.Contains(PredefinedTextViewRoles.PrimaryDocument);

            bool ok = hasDoc && hasDocRole && hasPrimary;
            if (!ok)
            {
                OutputLogger.Info("CompletionAttach", site + ": skipped non-primary view.");
            }
            return ok;
        }
    }
}
