using System.ComponentModel.Composition;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Formatting;
using Microsoft.VisualStudio.Utilities;

namespace OpenAiStudioVS.Completion
{
    [Export(typeof(ILineTransformSourceProvider))]
    [ContentType("code")]
    [ContentType("text")]
    [TextViewRole(PredefinedTextViewRoles.Document)]
    [TextViewRole(PredefinedTextViewRoles.PrimaryDocument)]
    internal sealed class GhostTextLineTransformSourceProvider : ILineTransformSourceProvider
    {
        public ILineTransformSource Create(IWpfTextView textView)
        {
            if (!ViewFilter.ShouldAttach(textView, "GhostTextLineTransformSourceProvider"))
            {
                return null;
            }

            return new GhostTextLineTransformSource(SuggestionSession.GetOrCreate(textView));
        }
    }

    internal sealed class GhostTextLineTransformSource : ILineTransformSource
    {
        private readonly SuggestionSession _session;

        public GhostTextLineTransformSource(SuggestionSession session)
        {
            _session = session;
        }

        public LineTransform GetLineTransform(ITextViewLine line, double yPosition, ViewRelativePosition placement)
        {
            int extraLines = _session.GetExtraLinesFor(line);
            if (extraLines <= 0)
            {
                return line.DefaultLineTransform;
            }

            return new LineTransform(
                line.DefaultLineTransform.TopSpace,
                line.DefaultLineTransform.BottomSpace + extraLines * line.TextHeight,
                line.DefaultLineTransform.VerticalScale);
        }
    }
}
