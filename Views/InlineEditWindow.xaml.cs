using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.VisualStudio.Shell;
using OpenAiStudioVS.Infrastructure;
using OpenAiStudioVS.Services;
using OpenAiStudioVS.Settings;
using Task = System.Threading.Tasks.Task;

namespace OpenAiStudioVS.Views
{
    public partial class InlineEditWindow : Window
    {
        private readonly ActiveDocumentContext _context;
        private readonly LlmClient _client = new LlmClient();
        private readonly string _originalText;
        private readonly int _targetStart;
        private readonly int _targetLength;
        private CancellationTokenSource _cts;
        private bool _loadingProfiles;

        public InlineEditWindow(ActiveDocumentContext context)
        {
            InitializeComponent();
            _context = context ?? throw new ArgumentNullException(nameof(context));

            if (!string.IsNullOrEmpty(_context.SelectedText))
            {
                _originalText = _context.SelectedText;
                _targetStart = _context.SelectionStart;
                _targetLength = _context.SelectionLength;
                TargetInfoTextBlock.Text = "目标：" + (_context.RelativePath ?? "当前文件") + "（选中片段）";
            }
            else
            {
                _originalText = _context.FullText ?? string.Empty;
                _targetStart = 0;
                _targetLength = _originalText.Length;
                TargetInfoTextBlock.Text = "目标：" + (_context.RelativePath ?? "当前文件") + "（整文件）";
            }

            OriginalCodeTextBox.Text = _originalText;
            LoadProfiles();
            Loaded += delegate { InstructionTextBox.Focus(); };
            Closed += delegate { CancelRequest(); };
        }

        private void LoadProfiles()
        {
            _loadingProfiles = true;
            try
            {
                PluginSettings settings = SettingsStore.Instance.Current;
                ProfileComboBox.Items.Clear();
                int selected = 0;
                for (int i = 0; i < settings.Profiles.Count; i++)
                {
                    ModelProfile p = settings.Profiles[i];
                    ProfileComboBox.Items.Add(new ComboBoxItem { Content = p.Name, Tag = p.Id });
                    if (string.Equals(p.Id, settings.ActiveProfileId, StringComparison.OrdinalIgnoreCase))
                    {
                        selected = i;
                    }
                }
                if (ProfileComboBox.Items.Count > 0)
                {
                    ProfileComboBox.SelectedIndex = selected;
                }
            }
            finally
            {
                _loadingProfiles = false;
            }
        }

        private void OnProfileSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loadingProfiles)
            {
                return;
            }

            ComboBoxItem item = ProfileComboBox.SelectedItem as ComboBoxItem;
            string id = item == null ? null : item.Tag as string;
            if (!string.IsNullOrEmpty(id))
            {
                SettingsStore.Instance.SetActiveProfile(id);
            }
        }

        private void OnInstructionKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && GenerateButton.IsEnabled)
            {
                e.Handled = true;
                _ = GenerateAsync();
            }
        }

        private void OnGenerateClick(object sender, RoutedEventArgs e)
        {
            _ = GenerateAsync();
        }

        private void OnStopClick(object sender, RoutedEventArgs e)
        {
            CancelRequest();
        }

        private void OnDiffClick(object sender, RoutedEventArgs e)
        {
            string proposed = ProposedCodeTextBox.Text ?? string.Empty;
            string fileName = string.IsNullOrEmpty(_context.FilePath) ? "code.txt" : _context.FilePath;
            _ = EditorService.OpenDiffPreviewAsync("AI 内联修改预览", fileName, _originalText, proposed);
        }

        private void OnApplyClick(object sender, RoutedEventArgs e)
        {
            string proposed = ProposedCodeTextBox.Text ?? string.Empty;
            _ = ThreadHelper.JoinableTaskFactory.RunAsync(async delegate
            {
                bool ok = await EditorService.ReplaceSpanAsync(_context.FilePath, _targetStart, _targetLength, proposed);
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                if (ok)
                {
                    StatusTextBlock.Text = "已应用到编辑器（可用 Ctrl+Z 撤销）";
                    Close();
                }
                else
                {
                    StatusTextBlock.Text = "应用失败：未找到目标编辑器视图。";
                }
            });
        }

        private void OnCloseClick(object sender, RoutedEventArgs e)
        {
            CancelRequest();
            Close();
        }

        private async Task GenerateAsync()
        {
            string instruction = (InstructionTextBox.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(instruction))
            {
                StatusTextBlock.Text = "请先输入修改指令。";
                return;
            }

            PluginSettings settings = SettingsStore.Instance.Current;
            ModelProfile profile = settings.GetActiveProfile();
            if (profile == null)
            {
                StatusTextBlock.Text = "请先在“工具 → OpenAI Studio 模型设置...”中配置模型。";
                return;
            }

            GenerateButton.IsEnabled = false;
            StopButton.IsEnabled = true;
            DiffButton.IsEnabled = false;
            ApplyButton.IsEnabled = false;
            ProposedCodeTextBox.Clear();
            StatusTextBlock.Text = "正在调用 " + profile.ChatModel + " 生成修改...";

            CancelRequest();
            var cts = new CancellationTokenSource();
            _cts = cts;
            var acc = new StringBuilder();
            int lastTick = 0;

            try
            {
                var messages = new List<ChatMessage>
                {
                    new ChatMessage
                    {
                        Role = "system",
                        Content = "You are a precise code editor. Modify the provided code according to the user's instruction. " +
                                  "Output ONLY the complete updated code ready to replace the original code verbatim. " +
                                  "Do NOT include explanations or markdown code fences."
                    },
                    new ChatMessage
                    {
                        Role = "user",
                        Content = "File: " + (_context.RelativePath ?? "untitled") + "\n" +
                                  "Language: " + _context.LanguageName + "\n" +
                                  "Instruction: " + instruction + "\n\n" +
                                  "Original code:\n" + _originalText
                    }
                };

                ChatTurnResult turn = await _client.StreamChatAsync(
                    profile,
                    messages,
                    null,
                    delta =>
                    {
                        if (!string.IsNullOrEmpty(delta.ContentDelta))
                        {
                            lock (acc) { acc.Append(delta.ContentDelta); }
                            int now = Environment.TickCount;
                            if (unchecked(now - lastTick) >= 40)
                            {
                                lastTick = now;
                                string snap;
                                lock (acc) { snap = acc.ToString(); }
                                _ = Dispatcher.BeginInvoke(new Action(() => ProposedCodeTextBox.Text = snap));
                            }
                        }
                    },
                    settings.ChatTimeoutSeconds,
                    cts.Token).ConfigureAwait(true);

                string cleaned = MarkdownCodeBlockParser.StripOuterCodeFence(turn.Content);
                ProposedCodeTextBox.Text = cleaned;
                DiffButton.IsEnabled = true;
                ApplyButton.IsEnabled = true;
                StatusTextBlock.Text = "生成完成，可先点“查看 VS Diff”核对再应用。";
            }
            catch (OperationCanceledException)
            {
                StatusTextBlock.Text = "已停止生成。";
            }
            catch (Exception ex)
            {
                OutputLogger.Error("InlineEdit", "Failed to generate inline edit.", ex);
                StatusTextBlock.Text = "生成失败：" + ex.Message;
            }
            finally
            {
                GenerateButton.IsEnabled = true;
                StopButton.IsEnabled = false;
                if (ReferenceEquals(_cts, cts))
                {
                    _cts = null;
                }
                cts.Dispose();
            }
        }

        private void CancelRequest()
        {
            CancellationTokenSource cts = _cts;
            if (cts != null && !cts.IsCancellationRequested)
            {
                try { cts.Cancel(); } catch { }
            }
        }
    }
}
