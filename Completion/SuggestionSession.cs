using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Formatting;
using OpenAiStudioVS.Infrastructure;
using OpenAiStudioVS.Services;
using OpenAiStudioVS.Settings;
using Task = System.Threading.Tasks.Task;

namespace OpenAiStudioVS.Completion
{
    internal sealed class SuggestionSession
    {
        private static readonly object PropertyKey = new object();
        private const int MaxPrefixChars = 3500;
        private const int MaxSuffixChars = 1500;

        private readonly IWpfTextView _view;
        private readonly LlmClient _client = new LlmClient();
        private readonly CompletionCache _cache = new CompletionCache(64);

        private CancellationTokenSource _cts;
        private IAdornmentLayer _layer;
        private string _suggestion;
        private ITrackingPoint _anchor;
        private ITextSnapshot _suggestionSnapshot;
        private bool _suppressBufferEvent;
        private int _extraLineCount;

        public static SuggestionSession GetOrCreate(IWpfTextView view)
        {
            return view.Properties.GetOrCreateSingletonProperty(PropertyKey, () => new SuggestionSession(view));
        }

        private SuggestionSession(IWpfTextView view)
        {
            _view = view;
            if (_view == null || _view.IsClosed)
            {
                return;
            }

            _view.TextBuffer.Changed += OnTextBufferChanged;
            _view.Caret.PositionChanged += OnCaretPositionChanged;
            _view.LayoutChanged += OnLayoutChanged;
            _view.Closed += OnClosed;
            SettingsStore.Instance.SettingsChanged += OnSettingsChanged;
        }

        public bool HasActiveSuggestion
        {
            get { return !string.IsNullOrEmpty(_suggestion); }
        }

        public int GetExtraLinesFor(ITextViewLine line)
        {
            if (_extraLineCount <= 0 || _anchor == null || line == null)
            {
                return 0;
            }

            try
            {
                ITextSnapshot snapshot = _view.TextSnapshot;
                int pos = _anchor.GetPosition(snapshot);
                if (pos >= line.Start.Position && pos <= line.EndIncludingLineBreak.Position)
                {
                    return _extraLineCount;
                }
            }
            catch
            {
                return 0;
            }

            return 0;
        }

        public void TriggerManual()
        {
            DismissSuggestion("manual trigger");
            CancelInFlight();
            if (_view == null || _view.IsClosed)
            {
                return;
            }
            var cts = new CancellationTokenSource();
            _cts = cts;
            _ = ScheduleAsync(0, true, cts);
        }

        public bool AcceptSuggestion()
        {
            if (!HasActiveSuggestion || _anchor == null)
            {
                return false;
            }

            string text = _suggestion;
            ITextSnapshot snapshot = _view.TextSnapshot;
            int pos = _anchor.GetPosition(snapshot);
            if (pos < 0 || pos > snapshot.Length)
            {
                DismissSuggestion("invalid anchor");
                return false;
            }

            DismissSuggestion("accepted");
            _suppressBufferEvent = true;
            try
            {
                using (ITextEdit edit = _view.TextBuffer.CreateEdit())
                {
                    edit.Insert(pos, text);
                    edit.Apply();
                }

                SnapshotPoint newCaret = new SnapshotPoint(_view.TextSnapshot, Math.Min(_view.TextSnapshot.Length, pos + text.Length));
                _view.Caret.MoveTo(newCaret);
                return true;
            }
            catch (Exception ex)
            {
                OutputLogger.Error("Completion", "Failed to accept suggestion.", ex);
                return false;
            }
            finally
            {
                _suppressBufferEvent = false;
            }
        }

        public bool AcceptNextWord()
        {
            if (!HasActiveSuggestion || _anchor == null)
            {
                return false;
            }

            string full = _suggestion;
            int len = FindNextWordLength(full);
            if (len <= 0)
            {
                return false;
            }

            if (len >= full.Length)
            {
                return AcceptSuggestion();
            }

            string chunk = full.Substring(0, len);
            string remaining = full.Substring(len);
            ITextSnapshot snapshot = _view.TextSnapshot;
            int pos = _anchor.GetPosition(snapshot);

            _suppressBufferEvent = true;
            try
            {
                using (ITextEdit edit = _view.TextBuffer.CreateEdit())
                {
                    edit.Insert(pos, chunk);
                    edit.Apply();
                }

                int newPos = Math.Min(_view.TextSnapshot.Length, pos + chunk.Length);
                _view.Caret.MoveTo(new SnapshotPoint(_view.TextSnapshot, newPos));
                ITrackingPoint newAnchor = _view.TextSnapshot.CreateTrackingPoint(newPos, PointTrackingMode.Negative);
                ShowSuggestion(newAnchor, remaining);
                return true;
            }
            catch (Exception ex)
            {
                OutputLogger.Error("Completion", "Failed to accept next word.", ex);
                DismissSuggestion("error");
                return false;
            }
            finally
            {
                _suppressBufferEvent = false;
            }
        }

        public void DismissSuggestion(string reason = null)
        {
            int prevExtraLines = _extraLineCount;
            ITrackingPoint prevAnchor = _anchor;

            _suggestion = null;
            _anchor = null;
            _suggestionSnapshot = null;
            _extraLineCount = 0;

            try
            {
                _layer?.RemoveAllAdornments();
            }
            catch
            {
                // Ignore adornment errors during view teardown.
            }

            if (prevExtraLines > 0 && prevAnchor != null && !_view.IsClosed)
            {
                InvalidateLineTransform(prevAnchor);
            }
        }

        private void OnSettingsChanged(object sender, EventArgs e)
        {
            _cache.Clear();
            CancelInFlight();
            _ = ThreadHelper.JoinableTaskFactory.RunAsync(async delegate
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                if (!_view.IsClosed)
                {
                    DismissSuggestion("settings changed");
                }
            });
        }

        private void OnTextBufferChanged(object sender, TextContentChangedEventArgs e)
        {
            if (_suppressBufferEvent)
            {
                return;
            }

            DismissSuggestion("buffer changed");
            CancelInFlight();

            PluginSettings settings = SettingsStore.Instance.Current;
            if (!settings.EnableAutoCompletion)
            {
                return;
            }

            var cts = new CancellationTokenSource();
            _cts = cts;
            _ = ScheduleAsync(settings.CompletionDebounceMs, false, cts);
        }

        private void OnCaretPositionChanged(object sender, CaretPositionChangedEventArgs e)
        {
            if (_suppressBufferEvent)
            {
                return;
            }

            if (HasActiveSuggestion)
            {
                DismissSuggestion("caret moved");
            }
        }

        private void OnLayoutChanged(object sender, TextViewLayoutChangedEventArgs e)
        {
            if (HasActiveSuggestion)
            {
                RedrawGhost();
            }
        }

        private void OnClosed(object sender, EventArgs e)
        {
            CancelInFlight();
            DismissSuggestion("view closed");
            _cache.Clear();
            _layer = null;
            if (_view != null)
            {
                _view.TextBuffer.Changed -= OnTextBufferChanged;
                _view.Caret.PositionChanged -= OnCaretPositionChanged;
                _view.LayoutChanged -= OnLayoutChanged;
                _view.Closed -= OnClosed;
                try { _view.Properties.RemoveProperty(PropertyKey); } catch { }
            }
            SettingsStore.Instance.SettingsChanged -= OnSettingsChanged;
        }

        private void CancelInFlight()
        {
            CancellationTokenSource cts = _cts;
            _cts = null;
            if (cts != null)
            {
                try { cts.Cancel(); } catch { }
            }
        }

        private async Task ScheduleAsync(int debounceMs, bool isManual, CancellationTokenSource cts)
        {
            CancellationToken ct = cts.Token;
            try
            {
                if (debounceMs > 0)
                {
                    await Task.Delay(debounceMs, ct).ConfigureAwait(false);
                }

                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(ct);
                if (_view.IsClosed || (!_view.HasAggregateFocus && !isManual))
                {
                    return;
                }

                if (!_view.Selection.IsEmpty)
                {
                    return;
                }

                PluginSettings settings = SettingsStore.Instance.Current;
                ModelProfile profile = settings.GetActiveProfile();
                if (profile == null)
                {
                    return;
                }

                ITextSnapshot snapshot = _view.TextSnapshot;
                int caretPos = _view.Caret.Position.BufferPosition.Position;
                if (caretPos < 0 || caretPos > snapshot.Length)
                {
                    return;
                }

                ITextSnapshotLine caretLine = snapshot.GetLineFromPosition(caretPos);
                string lineBefore = snapshot.GetText(caretLine.Start.Position, caretPos - caretLine.Start.Position);
                string lineAfter = snapshot.GetText(caretPos, caretLine.End.Position - caretPos);

                if (!isManual && string.IsNullOrWhiteSpace(lineBefore) && caretLine.LineNumber == 0)
                {
                    return;
                }

                int prefixStart = Math.Max(0, caretPos - MaxPrefixChars);
                int suffixLen = Math.Min(MaxSuffixChars, snapshot.Length - caretPos);
                string prefix = snapshot.GetText(prefixStart, caretPos - prefixStart);
                string suffix = snapshot.GetText(caretPos, suffixLen);
                string lineBreak = caretLine.GetLineBreakText();
                if (string.IsNullOrEmpty(lineBreak))
                {
                    lineBreak = snapshot.GetText().IndexOf("\r\n", StringComparison.Ordinal) >= 0 ? "\r\n" : "\n";
                }

                string filePath = string.Empty;
                if (_view.TextBuffer.Properties.TryGetProperty(typeof(ITextDocument), out ITextDocument doc))
                {
                    filePath = doc.FilePath ?? string.Empty;
                }
                else if (_view.TextDataModel != null &&
                         _view.TextDataModel.DocumentBuffer != null &&
                         _view.TextDataModel.DocumentBuffer.Properties.TryGetProperty(typeof(ITextDocument), out ITextDocument modelDoc))
                {
                    filePath = modelDoc.FilePath ?? string.Empty;
                }
                string languageName = _view.TextBuffer.ContentType == null ? "code" : _view.TextBuffer.ContentType.TypeName;
                ITrackingPoint anchor = snapshot.CreateTrackingPoint(caretPos, PointTrackingMode.Negative);

                string modelKey = profile.EffectiveCompletionModel;
                string compBaseUrl = profile.EffectiveCompletionBaseUrl ?? string.Empty;
                bool isLocalEndpoint =
                    compBaseUrl.IndexOf("localhost", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    compBaseUrl.IndexOf("127.0.0.1", StringComparison.OrdinalIgnoreCase) >= 0;
                if (string.IsNullOrWhiteSpace(profile.EffectiveCompletionApiKey) && !isLocalEndpoint)
                {
                    if (isManual)
                    {
                        OutputLogger.Warn("Completion", "No API key configured for remote endpoint: " + compBaseUrl);
                        await StatusBarHelper.SetAsync("OpenAI Studio: 请先配置 API Key（扩展 → OpenAI Studio → 模型设置）").ConfigureAwait(false);
                    }
                    else
                    {
                        OutputLogger.Info("Completion", "Skipped auto completion: API key is empty for " + compBaseUrl);
                    }
                    return;
                }

                if (_cache.TryGet(profile.Id, modelKey, prefix, suffix, out string cached))
                {
                    ShowSuggestion(anchor, cached);
                    return;
                }

                OutputLogger.Info("Completion", "Requesting completion model=" + modelKey + " mode=" + profile.CompletionMode + " manual=" + isManual);
                await StatusBarHelper.SetAsync("OpenAI Studio: 正在生成代码补全...").ConfigureAwait(false);
                string rawCompletion;
                try
                {
                    var req = new CompletionRequest
                    {
                        Prefix = prefix,
                        Suffix = suffix,
                        FilePath = filePath,
                        LanguageName = languageName,
                        MaxTokens = profile.MaxCompletionTokens,
                        MaxLines = settings.MaxCompletionLines,
                        StopSequences = new List<string> { "\n\n\n" }
                    };

                    rawCompletion = await _client.GetCompletionAsync(
                        profile,
                        req,
                        settings.CompletionTimeoutSeconds,
                        ct).ConfigureAwait(false);
                }
                finally
                {
                    await StatusBarHelper.ClearAsync().ConfigureAwait(false);
                }

                ct.ThrowIfCancellationRequested();

                int rawLen = rawCompletion == null ? 0 : rawCompletion.Length;
                string cleaned = CompletionPostProcessor.Clean(
                    rawCompletion,
                    lineBefore,
                    lineAfter,
                    suffix,
                    settings.MaxCompletionLines,
                    lineBreak);
                int cleanedLen = cleaned == null ? 0 : cleaned.Length;
                OutputLogger.Info("Completion", "Response rawLen=" + rawLen + " cleanedLen=" + cleanedLen);

                if (string.IsNullOrEmpty(cleaned))
                {
                    return;
                }

                _cache.Store(profile.Id, modelKey, prefix, suffix, cleaned);

                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(ct);
                if (_view.IsClosed)
                {
                    return;
                }

                int currentCaret = _view.Caret.Position.BufferPosition.Position;
                int anchorNow = anchor.GetPosition(_view.TextSnapshot);
                if (currentCaret != anchorNow)
                {
                    return;
                }

                ShowSuggestion(anchor, cleaned);
            }
            catch (OperationCanceledException)
            {
                // Expected whenever the user keeps typing.
            }
            catch (Exception ex)
            {
                OutputLogger.Error("Completion", "Completion request failed.", ex);
            }
            finally
            {
                if (ReferenceEquals(_cts, cts))
                {
                    _cts = null;
                }
                cts.Dispose();
            }
        }

        private void ShowSuggestion(ITrackingPoint anchor, string text)
        {
            _suggestion = text;
            _anchor = anchor;
            _suggestionSnapshot = _view.TextSnapshot;

            EnsureLayer();

            string[] lines = text.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None);
            int newExtraLines = Math.Max(0, lines.Length - 1);

            if (newExtraLines != _extraLineCount)
            {
                _extraLineCount = newExtraLines;
                InvalidateLineTransform(anchor);
                RedrawGhost();
            }
            else
            {
                RedrawGhost();
            }
            OutputLogger.Info("Completion", "Rendered ghost text len=" + text.Length + " lines=" + lines.Length);
        }

        private void EnsureLayer()
        {
            if (_layer != null)
            {
                return;
            }

            try
            {
                _layer = _view.GetAdornmentLayer(TextViewCreationListener.GhostTextLayerName);
            }
            catch (Exception ex)
            {
                OutputLogger.Error("Completion", "Unable to acquire ghost text adornment layer.", ex);
            }
        }

        private void InvalidateLineTransform(ITrackingPoint anchor)
        {
            if (anchor == null)
            {
                return;
            }

            try
            {
                int pos = Math.Max(0, Math.Min(anchor.GetPosition(_view.TextSnapshot), _view.TextSnapshot.Length));
                var anchorPoint = new SnapshotPoint(_view.TextSnapshot, pos);
                ITextViewLine anchorLine = _view.GetTextViewLineContainingBufferPosition(anchorPoint);
                if (anchorLine == null)
                {
                    return;
                }

                // Keep the line at its current viewport-relative Y position while re-querying BottomSpace.
                _view.DisplayTextLineContainingBufferPosition(
                    anchorPoint,
                    anchorLine.Top - _view.ViewportTop,
                    ViewRelativePosition.Top);
            }
            catch (Exception ex)
            {
                OutputLogger.Error("Completion", "Failed to invalidate line transform.", ex);
            }
        }

        private void RedrawGhost()
        {
            if (_layer == null || _anchor == null || string.IsNullOrEmpty(_suggestion) || _view.IsClosed)
            {
                return;
            }

            try
            {
                _layer.RemoveAllAdornments();

                ITextSnapshot snapshot = _view.TextSnapshot;
                int pos = _anchor.GetPosition(snapshot);
                if (pos < 0 || pos > snapshot.Length)
                {
                    return;
                }

                SnapshotPoint anchorPoint = new SnapshotPoint(snapshot, pos);
                ITextViewLine line = _view.GetTextViewLineContainingBufferPosition(anchorPoint);
                if (line == null || line.VisibilityState == VisibilityState.Unattached)
                {
                    return;
                }

                Typeface typeface = _view.FormattedLineSource.DefaultTextProperties.Typeface;
                double emSize = _view.FormattedLineSource.DefaultTextProperties.FontRenderingEmSize;

                var ghostBrush = new SolidColorBrush(Color.FromArgb(150, 148, 163, 184));
                ghostBrush.Freeze();
                var accentBrush = new SolidColorBrush(Color.FromRgb(14, 165, 233));
                accentBrush.Freeze();

                string[] lines = _suggestion.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None);
                double firstLeft = line.GetCharacterBounds(anchorPoint).Left;
                double restLeft = line.TextLeft;
                double rowHeight = line.TextHeight;

                var canvas = new Canvas
                {
                    IsHitTestVisible = false,
                    Background = null
                };

                double barHeight = Math.Max(1.0, lines.Length * rowHeight - 2.0);
                var bar = new Rectangle
                {
                    Width = 3,
                    Height = barHeight,
                    Fill = accentBrush,
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(bar, _view.ViewportLeft + 2);
                Canvas.SetTop(bar, line.TextTop + 1);
                canvas.Children.Add(bar);

                for (int i = 0; i < lines.Length; i++)
                {
                    double top = i == 0 ? line.TextTop : line.TextBottom + (i - 1) * rowHeight;
                    double left = i == 0 ? firstLeft : restLeft;

                    var tb = new TextBlock
                    {
                        Text = lines[i],
                        Foreground = ghostBrush,
                        FontFamily = typeface.FontFamily,
                        FontStyle = FontStyles.Italic,
                        FontWeight = typeface.Weight,
                        FontStretch = typeface.Stretch,
                        FontSize = emSize,
                        IsHitTestVisible = false,
                        TextWrapping = TextWrapping.NoWrap
                    };
                    Canvas.SetLeft(tb, left);
                    Canvas.SetTop(tb, top);
                    canvas.Children.Add(tb);
                }

                _layer.AddAdornment(
                    AdornmentPositioningBehavior.TextRelative,
                    new SnapshotSpan(anchorPoint, 0),
                    null,
                    canvas,
                    null);
            }
            catch (Exception ex)
            {
                OutputLogger.Error("Completion", "Failed to redraw ghost text.", ex);
            }
        }

        private static int FindNextWordLength(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return 0;
            }

            int i = 0;
            while (i < text.Length && char.IsWhiteSpace(text[i]))
            {
                i++;
            }

            if (i >= text.Length)
            {
                return text.Length;
            }

            if (char.IsLetterOrDigit(text[i]) || text[i] == '_')
            {
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_'))
                {
                    i++;
                }
            }
            else
            {
                i++;
            }

            return i;
        }
    }
}
