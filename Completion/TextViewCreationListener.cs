using System.ComponentModel.Composition;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Utilities;

namespace OpenAiStudioVS.Completion
{
    [Export(typeof(IWpfTextViewCreationListener))]
    [ContentType("code")]
    [ContentType("text")]
    [TextViewRole(PredefinedTextViewRoles.Document)]
    [TextViewRole(PredefinedTextViewRoles.PrimaryDocument)]
    [TextViewRole(PredefinedTextViewRoles.Editable)]
    [TextViewRole(PredefinedTextViewRoles.Interactive)]
    internal sealed class TextViewCreationListener : IWpfTextViewCreationListener
    {
        public const string GhostTextLayerName = "OpenAiStudio.GhostText";

        [Export(typeof(AdornmentLayerDefinition))]
        [Name(GhostTextLayerName)]
        [Order(After = PredefinedAdornmentLayers.Caret)]
        [TextViewRole(PredefinedTextViewRoles.Document)]
#pragma warning disable CS0649
        public AdornmentLayerDefinition GhostTextLayerDefinition;
#pragma warning restore CS0649

        public void TextViewCreated(IWpfTextView textView)
        {
            if (!ViewFilter.ShouldAttach(textView, "TextViewCreationListener"))
            {
                return;
            }

            SuggestionSession.GetOrCreate(textView);
        }
    }
}
