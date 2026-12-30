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
            if (!hasDoc && view.TextDataModel != null && view.TextDataModel.DocumentBuffer != null)
            {
                hasDoc = view.TextDataModel.DocumentBuffer.Properties.TryGetProperty(typeof(ITextDocument), out ITextDocument _);
            }

            bool hasDocRole = view.Roles.Contains(PredefinedTextViewRoles.Document);
            bool hasPrimary = view.Roles.Contains(PredefinedTextViewRoles.PrimaryDocument);
            string contentType = view.TextBuffer.ContentType == null ? "(unknown)" : view.TextBuffer.ContentType.TypeName;

            bool ok = hasDoc && hasDocRole && hasPrimary;
            if (ok)
            {
                OutputLogger.Info("CompletionAttach", site + ": ATTACH contentType=" + contentType);
            }
            else
            {
                OutputLogger.Info("CompletionAttach", site + ": skipped non-primary view contentType=" + contentType + " hasDoc=" + hasDoc + " docRole=" + hasDocRole + " primary=" + hasPrimary);
            }
            return ok;
        }
    }
}
