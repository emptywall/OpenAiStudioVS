using System.ComponentModel.Composition;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.TextManager.Interop;
using Microsoft.VisualStudio.Utilities;

namespace OpenAiStudioVS.Completion
{
    [Export(typeof(IVsTextViewCreationListener))]
    [ContentType("code")]
    [ContentType("text")]
    [TextViewRole(PredefinedTextViewRoles.Document)]
    [TextViewRole(PredefinedTextViewRoles.PrimaryDocument)]
    [TextViewRole(PredefinedTextViewRoles.Editable)]
    [TextViewRole(PredefinedTextViewRoles.Interactive)]
    internal sealed class CommandFilterProvider : IVsTextViewCreationListener
    {
#pragma warning disable CS0649
        [Import]
        internal IVsEditorAdaptersFactoryService AdaptersFactory;
#pragma warning restore CS0649

        public void VsTextViewCreated(IVsTextView textViewAdapter)
        {
            if (AdaptersFactory == null)
            {
                return;
            }

            IWpfTextView view = AdaptersFactory.GetWpfTextView(textViewAdapter);
            if (view == null || view.IsClosed || !ViewFilter.ShouldAttach(view, "CommandFilterProvider"))
            {
                return;
            }

            var filter = new CommandFilter(view, textViewAdapter);
            textViewAdapter.AddCommandFilter(filter, out Microsoft.VisualStudio.OLE.Interop.IOleCommandTarget next);
            filter.Next = next;
        }
    }
}
