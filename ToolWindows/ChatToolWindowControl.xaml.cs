using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.VisualStudio.Shell;
using Newtonsoft.Json.Linq;
using OpenAiStudioVS.Infrastructure;
using OpenAiStudioVS.Services;
using OpenAiStudioVS.Settings;
using OpenAiStudioVS.Views;
using Task = System.Threading.Tasks.Task;

namespace OpenAiStudioVS.ToolWindows
{
    public partial class ChatToolWindowControl : UserControl
    {
        private const int MaxAgentIterations = 25;

        private readonly LlmClient _client = new LlmClient();
        private readonly List<ChatMessage> _history = new List<ChatMessage>();

        private CancellationTokenSource _activeCts;
        private bool _isLoadingProfiles;
        private bool _isBusy;
        private bool _eventsHooked;

        public ChatToolWindowControl()
        {
            InitializeComponent();
            RefreshProfilesCombo();
            UpdateModeUi();
            AppendWelcomeCard();
        }

        private void OnControlLoaded(object sender, RoutedEventArgs e)
        {
            if (!_eventsHooked)
            {
                SettingsStore.Instance.SettingsChanged += OnSettingsChanged;
                _eventsHooked = true;
            }
            RefreshProfilesCombo();
        }

        private void OnControlUnloaded(object sender, RoutedEventArgs e)
        {
            if (_eventsHooked)
            {
                SettingsStore.Instance.SettingsChanged -= OnSettingsChanged;
                _eventsHooked = false;
            }
        }

        private void OnSettingsChanged(object sender, EventArgs e)
        {
            _ = Dispatcher.BeginInvoke(new Action(RefreshProfilesCombo));
        }

        private void RefreshProfilesCombo()
        {
            _isLoadingProfiles = true;
            try
            {
                PluginSettings settings = SettingsStore.Instance.Current;
                ProfileComboBox.Items.Clear();

                int selectedIndex = 0;
                for (int i = 0; i < settings.Profiles.Count; i++)
                {
                    ModelProfile profile = settings.Profiles[i];
                    var item = new ComboBoxItem
                    {
                        Content = profile.Name + "  (" + profile.ChatModel + ")",
                        Tag = profile.Id
                    };
                    ProfileComboBox.Items.Add(item);
                    if (string.Equals(profile.Id, settings.ActiveProfileId, StringComparison.OrdinalIgnoreCase))
                    {
                        selectedIndex = i;
                    }
                }

                if (ProfileComboBox.Items.Count > 0)
                {
                    ProfileComboBox.SelectedIndex = selectedIndex;
                }

                AutoApplyCheckBox.IsChecked = settings.EnableAgentAutoApply;
            }
            finally
            {
                _isLoadingProfiles = false;
            }
        }

        private void OnProfileSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoadingProfiles)
            {
                return;
            }

            ComboBoxItem item = ProfileComboBox.SelectedItem as ComboBoxItem;
            string profileId = item == null ? null : item.Tag as string;
            if (!string.IsNullOrEmpty(profileId))
            {
                SettingsStore.Instance.SetActiveProfile(profileId);
            }
        }

        private void OnModeSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateModeUi();
        }

        private void OnAutoApplyChanged(object sender, RoutedEventArgs e)
        {
            if (_isLoadingProfiles)
            {
                return;
            }

            PluginSettings settings = SettingsStore.Instance.Current;
            settings.EnableAgentAutoApply = AutoApplyCheckBox.IsChecked == true;
            SettingsStore.Instance.Save(settings);
        }

        private void UpdateModeUi()
        {
            if (AutoApplyCheckBox == null)
            {
                return;
            }
            AutoApplyCheckBox.Visibility = IsAgentMode() ? Visibility.Visible : Visibility.Collapsed;
        }

        private bool IsAgentMode()
        {
            ComboBoxItem item = ModeComboBox == null ? null : ModeComboBox.SelectedItem as ComboBoxItem;
            return item != null && string.Equals(item.Tag as string, "agent", StringComparison.OrdinalIgnoreCase);
        }

        private void OnNewChatClick(object sender, RoutedEventArgs e)
        {
            if (_isBusy)
            {
                CancelActiveRequest();
            }

            _history.Clear();
            MessagesPanel.Children.Clear();
            AppendWelcomeCard();
            StatusTextBlock.Text = "已开始新会话";
        }

        private void OnSettingsClick(object sender, RoutedEventArgs e)
        {
            var window = new SettingsWindow();
            window.Owner = Window.GetWindow(this);
            window.ShowDialog();
            RefreshProfilesCombo();
        }

        private void OnPromptKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
            {
                e.Handled = true;
                if (!_isBusy)
                {
                    _ = SendCurrentPromptAsync();
                }
            }
        }

        private void OnSendClick(object sender, RoutedEventArgs e)
        {
            if (!_isBusy)
            {
                _ = SendCurrentPromptAsync();
            }
        }

        private void OnStopClick(object sender, RoutedEventArgs e)
        {
            CancelActiveRequest();
        }

        public async Task SubmitExternalPromptAsync(string prompt, ActiveDocumentContext docContext)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            if (_isBusy)
            {
                CancelActiveRequest();
            }

            await ExecuteConversationTurnAsync(prompt, docContext, true);
        }

        private Task SendCurrentPromptAsync()
        {
            string userText = (PromptTextBox.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(userText))
            {
                return Task.CompletedTask;
            }

            PromptTextBox.Clear();
            return ExecuteConversationTurnAsync(userText, null, false);
        }

        private async Task ExecuteConversationTurnAsync(string displayText, ActiveDocumentContext suppliedCtx, bool forceIncludeCtx)
        {
            PluginSettings settings = SettingsStore.Instance.Current;
            ModelProfile profile = settings.GetActiveProfile();
            if (profile == null)
            {
                AppendErrorCard("未找到可用的模型配置，请先点击“设置”添加模型或第三方网关。");
                return;
            }

            bool includeFile = forceIncludeCtx || IncludeFileCheckBox.IsChecked == true;
            bool includeSelection = forceIncludeCtx || IncludeSelectionCheckBox.IsChecked == true;
            ActiveDocumentContext ctx = suppliedCtx;
            if (ctx == null && (includeFile || includeSelection))
            {
                ctx = await EditorService.GetActiveDocumentContextAsync();
            }

            if (ctx != null && !string.IsNullOrEmpty(ctx.RelativePath))
            {
                ActiveFileHintTextBlock.Text = ctx.RelativePath + " (L" + ctx.CaretLine + ")";
            }

            string wireContent = BuildUserMessageWithContext(displayText, ctx, includeFile, includeSelection);
            string badge = BuildContextBadge(ctx, includeFile, includeSelection);
            AppendUserCard(displayText, badge);

            _history.Add(new ChatMessage { Role = "user", Content = wireContent });

            SetBusy(true);
            _activeCts = new CancellationTokenSource();
            CancellationToken ct = _activeCts.Token;

            try
            {
                bool agentMode = IsAgentMode();
                string solutionRoot = agentMode ? await EditorService.GetSolutionRootAsync() : string.Empty;
                JArray tools = agentMode && !string.IsNullOrWhiteSpace(solutionRoot)
                    ? WorkspaceToolExecutor.GetToolSchemas()
                    : null;

                var executor = new WorkspaceToolExecutor(
                    solutionRoot,
                    settings.EnableAgentAutoApply,
                    edit => _ = Dispatcher.BeginInvoke(new Action(() => AppendPendingEditCard(edit))));

                bool hitLengthLimit = false;
                bool hitStreamTruncated = false;
                bool hitIterationLimit = false;
                string lastStreamError = string.Empty;

                int iterations = agentMode ? MaxAgentIterations : 1;
                for (int step = 0; step < iterations; step++)
                {
                    ct.ThrowIfCancellationRequested();
                    StatusTextBlock.Text = agentMode && step > 0
                        ? ("Agent 正在执行第 " + (step + 1) + " 轮推理...")
                        : ("正在请求 " + profile.ChatModel + "...");

                    List<ChatMessage> requestMessages = BuildRequestMessages(agentMode, solutionRoot);
                    AssistantCardRefs card = CreateStreamingAssistantCard(profile.ChatModel);

                    var reasoningAcc = new StringBuilder();
                    var contentAcc = new StringBuilder();
                    int lastUiTick = 0;

                    ChatTurnResult turn = await _client.StreamChatAsync(
                        profile,
                        requestMessages,
                        tools,
                        delta =>
                        {
                            if (!string.IsNullOrEmpty(delta.ReasoningDelta))
                            {
                                lock (reasoningAcc) { reasoningAcc.Append(delta.ReasoningDelta); }
                            }
                            if (!string.IsNullOrEmpty(delta.ContentDelta))
                            {
                                lock (contentAcc) { contentAcc.Append(delta.ContentDelta); }
                            }

                            int now = Environment.TickCount;
                            if (unchecked(now - lastUiTick) >= 40)
                            {
                                lastUiTick = now;
                                string rSnapshot;
                                string cSnapshot;
                                lock (reasoningAcc) { rSnapshot = reasoningAcc.ToString(); }
                                lock (contentAcc) { cSnapshot = contentAcc.ToString(); }
                                _ = Dispatcher.BeginInvoke(new Action(() => UpdateStreamingAssistantCard(card, rSnapshot, cSnapshot)));
                            }
                        },
                        settings.ChatTimeoutSeconds,
                        ct).ConfigureAwait(true);

                    FinalizeAssistantCard(card, turn.Reasoning, turn.Content);

                    _history.Add(new ChatMessage
                    {
                        Role = "assistant",
                        Content = turn.Content,
                        ReasoningContent = turn.Reasoning,
                        ToolCalls = turn.ToolCalls
                    });

                    if (!string.IsNullOrEmpty(turn.StreamError))
                    {
                        lastStreamError = turn.StreamError;
                        break;
                    }

                    if (string.Equals(turn.FinishReason, "length", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(turn.FinishReason, "max_tokens", StringComparison.OrdinalIgnoreCase))
                    {
                        hitLengthLimit = true;
                        break;
                    }

                    if (turn.StreamTruncated)
                    {
                        hitStreamTruncated = true;
                        break;
                    }

                    if (!agentMode || turn.ToolCalls == null || turn.ToolCalls.Count == 0)
                    {
                        break;
                    }

                    foreach (ToolCallInfo call in turn.ToolCalls)
                    {
                        ct.ThrowIfCancellationRequested();
                        StatusTextBlock.Text = "正在执行工具: " + call.Name;
                        string toolResult = await executor.ExecuteAsync(call).ConfigureAwait(true);
                        AppendToolCallBadge(call, toolResult);

                        _history.Add(new ChatMessage
                        {
                            Role = "tool",
                            ToolCallId = string.IsNullOrEmpty(call.Id) ? Guid.NewGuid().ToString("N") : call.Id,
                            Name = call.Name,
                            Content = toolResult
                        });
                    }

                    if (step == iterations - 1)
                    {
                        hitIterationLimit = true;
                    }
                }

                if (!string.IsNullOrEmpty(lastStreamError))
                {
                    AppendErrorCard("网关流式返回中断：" + lastStreamError);
                    StatusTextBlock.Text = "流式出错";
                }
                else if (hitLengthLimit)
                {
                    string limitLabel = profile.MaxChatTokens > 0
                        ? ("当前 max_tokens=" + profile.MaxChatTokens)
                        : "已达到模型/网关默认最大输出长度";
                    AppendContinueWarningCard(
                        "回复被长度上限截断（finish_reason=length，" + limitLabel + "）。思考模型会把思考过程也计入输出额度，可点击下方按钮继续生成。",
                        "继续生成",
                        profile.MaxChatTokens > 0);
                    StatusTextBlock.Text = "已达到最大输出长度 (finish_reason=length)";
                }
                else if (hitStreamTruncated)
                {
                    AppendContinueWarningCard(
                        "SSE 连接在收到 [DONE] 或 finish_reason 前提前断开，回复可能不完整。可点击下方按钮继续生成，或在“视图 → 输出 → OpenAI Studio”查看日志。",
                        "继续生成",
                        false);
                    StatusTextBlock.Text = "连接提前断开（可能未完成）";
                }
                else if (hitIterationLimit)
                {
                    AppendContinueWarningCard(
                        "Agent 已达到单次最大工具调用步数上限（" + MaxAgentIterations + " 步），任务可能尚未收尾。可点击下方按钮继续执行。",
                        "继续执行",
                        false);
                    StatusTextBlock.Text = "达到 Agent 最大步数上限 (" + MaxAgentIterations + ")";
                }
                else
                {
                    StatusTextBlock.Text = "完成";
                }
            }
            catch (OperationCanceledException)
            {
                AppendInfoCard("已停止当前生成。");
                StatusTextBlock.Text = "已停止";
            }
            catch (Exception ex)
            {
                OutputLogger.Error("Chat", "Chat turn failed.", ex);
                AppendErrorCard("请求失败：" + ex.Message);
                StatusTextBlock.Text = "出错";
            }
            finally
            {
                SetBusy(false);
                if (_activeCts != null)
                {
                    _activeCts.Dispose();
                    _activeCts = null;
                }
            }
        }

        private List<ChatMessage> BuildRequestMessages(bool agentMode, string solutionRoot)
        {
            string sysPrompt = agentMode
                ? ("你是嵌入在 Visual Studio 2026 中的专业 AI 编程智能体。当前工作区根目录: " + solutionRoot +
                   "。\n请使用简体中文回答。修改文件前请先用 read_file 核对精确内容，再用 edit_file 或 write_file 发起修改。" +
                   "如需新建/修改多个文件，可分步调用工具。给出代码时保持清晰、可直接编译。")
                : ("你是嵌入在 Visual Studio 2026 中的专业 AI 编程助手。请使用简体中文简洁准确地回答问题。" +
                   "提供代码片段时请使用带语言标记的 Markdown 代码块（例如 ```csharp）。");

            var list = new List<ChatMessage>
            {
                new ChatMessage { Role = "system", Content = sysPrompt }
            };
            list.AddRange(_history);
            return list;
        }

        private static string BuildUserMessageWithContext(
            string prompt,
            ActiveDocumentContext ctx,
            bool includeFile,
            bool includeSelection)
        {
            if (ctx == null)
            {
                return prompt;
            }

            var sb = new StringBuilder();
            if (includeSelection && !string.IsNullOrWhiteSpace(ctx.SelectedText))
            {
                sb.AppendLine("当前选中代码（文件：" + (ctx.RelativePath ?? "untitled") + "，语言：" + ctx.LanguageName + "）：");
                sb.AppendLine("```" + ctx.LanguageName);
                sb.AppendLine(ctx.SelectedText);
                sb.AppendLine("```");
                sb.AppendLine();
            }

            if (includeFile && !string.IsNullOrWhiteSpace(ctx.FullText))
            {
                string content = ctx.FullText;
                if (content.Length > 20000)
                {
                    content = content.Substring(0, 20000) + "\n// ... (文件过长已截断)";
                }
                sb.AppendLine("当前打开文件完整内容（" + (ctx.RelativePath ?? "untitled") + "，光标第 " + ctx.CaretLine + " 行）：");
                sb.AppendLine("```" + ctx.LanguageName);
                sb.AppendLine(content);
                sb.AppendLine("```");
                sb.AppendLine();
            }

            sb.Append(prompt);
            return sb.ToString();
        }

        private static string BuildContextBadge(ActiveDocumentContext ctx, bool includeFile, bool includeSelection)
        {
            if (ctx == null)
            {
                return string.Empty;
            }

            var parts = new List<string>();
            if (includeSelection && !string.IsNullOrWhiteSpace(ctx.SelectedText))
            {
                parts.Add("已附带选中代码");
            }
            if (includeFile && !string.IsNullOrWhiteSpace(ctx.FullText))
            {
                parts.Add("已附带文件 " + ctx.RelativePath);
            }
            return string.Join(" · ", parts.ToArray());
        }

        private void SetBusy(bool busy)
        {
            _isBusy = busy;
            SendButton.IsEnabled = !busy;
            StopButton.IsEnabled = busy;
            ProfileComboBox.IsEnabled = !busy;
        }

        private void CancelActiveRequest()
        {
            if (_activeCts != null && !_activeCts.IsCancellationRequested)
            {
                try { _activeCts.Cancel(); } catch { }
            }
        }

        // ---------------------- UI Card Builders ----------------------

        private void AppendWelcomeCard()
        {
            var tb = new TextBlock
            {
                Text = "欢迎使用 OpenAI Studio for Visual Studio。\n" +
                       "• 点击右上角“设置”接入 DeepSeek / New API / LiteLLM / OpenRouter / 本地 Ollama 等第三方模型与网关。\n" +
                       "• 切换到“智能体 Agent”模式后，AI 可自动检索工作区文件并生成 Diff 卡片供你审阅应用。\n" +
                       "• 快捷键：Ctrl+Alt+Y 对话 | Ctrl+Shift+Alt+K 内联修改 | Ctrl+Shift+Alt+L 触发补全 | Tab 接受灰字。",
                TextWrapping = TextWrapping.Wrap,
                Opacity = 0.8,
                LineHeight = 20
            };

            var border = new Border
            {
                Padding = new Thickness(10),
                Margin = new Thickness(0, 0, 0, 8),
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Color.FromArgb(24, 14, 165, 233)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(80, 14, 165, 233)),
                BorderThickness = new Thickness(1),
                Child = tb
            };
            MessagesPanel.Children.Add(border);
        }

        private void AppendUserCard(string text, string contextBadge)
        {
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = "你",
                FontWeight = FontWeights.SemiBold,
                FontSize = 11,
                Opacity = 0.75,
                Margin = new Thickness(0, 0, 0, 3)
            });

            if (!string.IsNullOrEmpty(contextBadge))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = contextBadge,
                    FontSize = 10,
                    Foreground = new SolidColorBrush(Color.FromRgb(14, 165, 233)),
                    Margin = new Thickness(0, 0, 0, 4)
                });
            }

            stack.Children.Add(new TextBox
            {
                Text = text,
                IsReadOnly = true,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Foreground = Foreground,
                TextWrapping = TextWrapping.Wrap
            });

            var card = new Border
            {
                Padding = new Thickness(9),
                Margin = new Thickness(16, 0, 0, 8),
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Color.FromArgb(30, 56, 113, 225)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(80, 56, 113, 225)),
                BorderThickness = new Thickness(1),
                Child = stack
            };
            MessagesPanel.Children.Add(card);
            ScrollToBottom();
        }

        private sealed class AssistantCardRefs
        {
            public Expander ReasoningExpander;
            public TextBox ReasoningTextBox;
            public StackPanel BodyPanel;
            public TextBox StreamingTextBox;
        }

        private AssistantCardRefs CreateStreamingAssistantCard(string modelName)
        {
            var rootStack = new StackPanel();
            rootStack.Children.Add(new TextBlock
            {
                Text = "AI · " + modelName,
                FontWeight = FontWeights.SemiBold,
                FontSize = 11,
                Opacity = 0.75,
                Margin = new Thickness(0, 0, 0, 4)
            });

            var reasoningBox = new TextBox
            {
                IsReadOnly = true,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Foreground = Foreground,
                Opacity = 0.75,
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap
            };
            var reasoningExpander = new Expander
            {
                Header = "思考过程",
                IsExpanded = false,
                Visibility = Visibility.Collapsed,
                Margin = new Thickness(0, 0, 0, 6),
                Content = new Border
                {
                    Padding = new Thickness(6),
                    Background = new SolidColorBrush(Color.FromArgb(18, 128, 128, 128)),
                    CornerRadius = new CornerRadius(4),
                    Child = reasoningBox
                }
            };
            rootStack.Children.Add(reasoningExpander);

            var bodyPanel = new StackPanel();
            var streamingBox = new TextBox
            {
                Text = "正在生成...",
                IsReadOnly = true,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Foreground = Foreground,
                TextWrapping = TextWrapping.Wrap
            };
            bodyPanel.Children.Add(streamingBox);
            rootStack.Children.Add(bodyPanel);

            var card = new Border
            {
                Padding = new Thickness(9),
                Margin = new Thickness(0, 0, 8, 8),
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Color.FromArgb(20, 128, 128, 128)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(64, 128, 128, 128)),
                BorderThickness = new Thickness(1),
                Child = rootStack
            };

            MessagesPanel.Children.Add(card);
            ScrollToBottom();

            return new AssistantCardRefs
            {
                ReasoningExpander = reasoningExpander,
                ReasoningTextBox = reasoningBox,
                BodyPanel = bodyPanel,
                StreamingTextBox = streamingBox
            };
        }

        private void UpdateStreamingAssistantCard(AssistantCardRefs card, string reasoning, string content)
        {
            if (!string.IsNullOrEmpty(reasoning))
            {
                card.ReasoningExpander.Visibility = Visibility.Visible;
                card.ReasoningTextBox.Text = reasoning;
            }
            if (!string.IsNullOrEmpty(content))
            {
                card.StreamingTextBox.Text = content;
            }
            ScrollToBottom();
        }

        private void FinalizeAssistantCard(AssistantCardRefs card, string reasoning, string content)
        {
            if (!string.IsNullOrEmpty(reasoning))
            {
                card.ReasoningExpander.Visibility = Visibility.Visible;
                card.ReasoningTextBox.Text = reasoning;
            }

            card.BodyPanel.Children.Clear();
            List<MarkdownSegment> segments = MarkdownCodeBlockParser.Parse(content);
            if (segments.Count == 0)
            {
                card.BodyPanel.Children.Add(new TextBlock
                {
                    Text = string.IsNullOrEmpty(content) ? "(模型仅发起了工具调用)" : content,
                    Opacity = 0.7,
                    FontStyle = FontStyles.Italic,
                    TextWrapping = TextWrapping.Wrap
                });
            }
            else
            {
                foreach (MarkdownSegment seg in segments)
                {
                    if (!seg.IsCodeBlock)
                    {
                        card.BodyPanel.Children.Add(new TextBox
                        {
                            Text = seg.Content,
                            IsReadOnly = true,
                            BorderThickness = new Thickness(0),
                            Background = Brushes.Transparent,
                            Foreground = Foreground,
                            TextWrapping = TextWrapping.Wrap,
                            Margin = new Thickness(0, 0, 0, 6)
                        });
                    }
                    else
                    {
                        card.BodyPanel.Children.Add(BuildCodeBlockCard(seg.Language, seg.Content));
                    }
                }
            }

            ScrollToBottom();
        }

        private UIElement BuildCodeBlockCard(string language, string code)
        {
            var outer = new StackPanel();
            var header = new DockPanel
            {
                Margin = new Thickness(0, 0, 0, 4)
            };

            header.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(language) ? "code" : language,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Opacity = 0.75,
                VerticalAlignment = VerticalAlignment.Center
            });

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            DockPanel.SetDock(buttons, Dock.Right);

            var copyBtn = MakeSmallButton("复制");
            copyBtn.Click += delegate { Clipboard.SetText(code ?? string.Empty); StatusTextBlock.Text = "已复制代码"; };

            var insertBtn = MakeSmallButton("插入光标");
            insertBtn.Click += delegate { _ = EditorService.InsertAtCaretAsync(code); StatusTextBlock.Text = "已插入光标位置"; };

            var replaceBtn = MakeSmallButton("替换选中");
            replaceBtn.Click += delegate { _ = EditorService.ReplaceSelectionAsync(code); StatusTextBlock.Text = "已替换选中代码"; };

            var diffBtn = MakeSmallButton("对比 Diff");
            diffBtn.Click += delegate
            {
                _ = ThreadHelper.JoinableTaskFactory.RunAsync(async delegate
                {
                    ActiveDocumentContext ctx = await EditorService.GetActiveDocumentContextAsync();
                    string orig = ctx == null ? string.Empty : (string.IsNullOrEmpty(ctx.SelectedText) ? ctx.FullText : ctx.SelectedText);
                    string fname = ctx == null || string.IsNullOrEmpty(ctx.FilePath) ? ("snippet." + (string.IsNullOrWhiteSpace(language) ? "txt" : language)) : ctx.FilePath;
                    await EditorService.OpenDiffPreviewAsync("AI 代码对比", fname, orig, code);
                });
            };

            buttons.Children.Add(copyBtn);
            buttons.Children.Add(insertBtn);
            buttons.Children.Add(replaceBtn);
            buttons.Children.Add(diffBtn);
            header.Children.Add(buttons);
            outer.Children.Add(header);

            outer.Children.Add(new TextBox
            {
                Text = code,
                IsReadOnly = true,
                FontFamily = new FontFamily("Consolas, Cascadia Mono, Courier New"),
                FontSize = 12,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Background = new SolidColorBrush(Color.FromArgb(26, 0, 0, 0)),
                Foreground = Foreground,
                BorderBrush = new SolidColorBrush(Color.FromArgb(50, 128, 128, 128)),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(6)
            });

            return new Border
            {
                Margin = new Thickness(0, 2, 0, 8),
                Padding = new Thickness(6),
                CornerRadius = new CornerRadius(4),
                Background = new SolidColorBrush(Color.FromArgb(16, 128, 128, 128)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(60, 128, 128, 128)),
                BorderThickness = new Thickness(1),
                Child = outer
            };
        }

        private void AppendToolCallBadge(ToolCallInfo call, string resultJson)
        {
            string shortSummary = call.Name + " " + (call.Arguments.Length > 100 ? call.Arguments.Substring(0, 100) + "..." : call.Arguments);
            string shortResult = resultJson != null && resultJson.Length > 1200 ? resultJson.Substring(0, 1200) + "..." : resultJson;

            var expander = new Expander
            {
                Header = "工具调用: " + shortSummary,
                FontSize = 11,
                IsExpanded = false,
                Content = new TextBox
                {
                    Text = shortResult,
                    IsReadOnly = true,
                    FontFamily = new FontFamily("Consolas, Courier New"),
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap,
                    BorderThickness = new Thickness(0),
                    Background = Brushes.Transparent,
                    Foreground = Foreground,
                    Opacity = 0.85
                }
            };

            MessagesPanel.Children.Add(new Border
            {
                Margin = new Thickness(0, 0, 8, 6),
                Padding = new Thickness(6, 4, 6, 4),
                CornerRadius = new CornerRadius(4),
                Background = new SolidColorBrush(Color.FromArgb(20, 16, 185, 129)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(70, 16, 185, 129)),
                BorderThickness = new Thickness(1),
                Child = expander
            });
            ScrollToBottom();
        }

        private void AppendPendingEditCard(PendingFileEdit edit)
        {
            var statusLabel = new TextBlock
            {
                Text = edit.IsApplied ? "已自动应用修改" : (edit.IsNewFile ? "待确认：新建文件" : "待确认：修改文件"),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(edit.IsApplied ? Color.FromRgb(22, 163, 74) : Color.FromRgb(217, 119, 6))
            };

            var stack = new StackPanel();
            stack.Children.Add(statusLabel);
            stack.Children.Add(new TextBlock
            {
                Text = edit.RelativePath + (string.IsNullOrWhiteSpace(edit.Explanation) ? string.Empty : (" — " + edit.Explanation)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 6)
            });

            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            var diffBtn = MakeSmallButton("查看 VS Diff");
            diffBtn.Click += delegate
            {
                _ = EditorService.OpenDiffPreviewAsync("Agent Diff: " + edit.RelativePath, edit.RelativePath, edit.OriginalContent, edit.ProposedContent);
            };
            actions.Children.Add(diffBtn);

            if (!edit.IsApplied)
            {
                var applyBtn = MakeSmallButton("应用修改");
                var ignoreBtn = MakeSmallButton("忽略");

                applyBtn.Click += delegate
                {
                    _ = ThreadHelper.JoinableTaskFactory.RunAsync(async delegate
                    {
                        bool ok = await EditorService.ApplyFileEditAsync(edit);
                        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                        statusLabel.Text = ok ? "已应用修改（打开的文档支持 Ctrl+Z 撤销）" : "应用失败，请查看输出日志";
                        statusLabel.Foreground = new SolidColorBrush(ok ? Color.FromRgb(22, 163, 74) : Color.FromRgb(220, 38, 38));
                        applyBtn.IsEnabled = !ok;
                        ignoreBtn.IsEnabled = !ok;
                    });
                };

                ignoreBtn.Click += delegate
                {
                    edit.IsDismissed = true;
                    statusLabel.Text = "已忽略";
                    statusLabel.Foreground = new SolidColorBrush(Colors.Gray);
                    applyBtn.IsEnabled = false;
                    ignoreBtn.IsEnabled = false;
                };

                actions.Children.Add(applyBtn);
                actions.Children.Add(ignoreBtn);
            }

            stack.Children.Add(actions);

            MessagesPanel.Children.Add(new Border
            {
                Margin = new Thickness(0, 0, 8, 8),
                Padding = new Thickness(8),
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Color.FromArgb(24, 217, 119, 6)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(90, 217, 119, 6)),
                BorderThickness = new Thickness(1),
                Child = stack
            });
            ScrollToBottom();
        }

        private void AppendInfoCard(string message)
        {
            MessagesPanel.Children.Add(new TextBlock
            {
                Text = message,
                Opacity = 0.7,
                FontStyle = FontStyles.Italic,
                Margin = new Thickness(4, 0, 4, 8),
                TextWrapping = TextWrapping.Wrap
            });
            ScrollToBottom();
        }

        private void AppendContinueWarningCard(string message, string continueButtonText, bool showSetUnlimitedButton)
        {
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = message,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 6)
            });

            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            var continueBtn = MakeSmallButton(continueButtonText);
            continueBtn.Click += delegate
            {
                if (!_isBusy)
                {
                    _ = ExecuteConversationTurnAsync("请从刚才中断的地方继续完成，不要重复已经输出的内容。", null, false);
                }
            };
            actions.Children.Add(continueBtn);

            if (showSetUnlimitedButton)
            {
                var unlimitedBtn = MakeSmallButton("设为不限制 (0) 并继续");
                unlimitedBtn.Click += delegate
                {
                    if (_isBusy)
                    {
                        return;
                    }
                    PluginSettings current = SettingsStore.Instance.Current;
                    ModelProfile active = current.GetActiveProfile();
                    if (active != null)
                    {
                        active.MaxChatTokens = 0;
                        SettingsStore.Instance.Save(current);
                    }
                    _ = ExecuteConversationTurnAsync("请从刚才中断的地方继续完成，不要重复已经输出的内容。", null, false);
                };
                actions.Children.Add(unlimitedBtn);
            }

            stack.Children.Add(actions);

            MessagesPanel.Children.Add(new Border
            {
                Margin = new Thickness(0, 0, 8, 8),
                Padding = new Thickness(8),
                CornerRadius = new CornerRadius(4),
                Background = new SolidColorBrush(Color.FromArgb(26, 217, 119, 6)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(100, 217, 119, 6)),
                BorderThickness = new Thickness(1),
                Child = stack
            });
            ScrollToBottom();
        }

        private void AppendErrorCard(string message)
        {
            MessagesPanel.Children.Add(new Border
            {
                Margin = new Thickness(0, 0, 8, 8),
                Padding = new Thickness(8),
                CornerRadius = new CornerRadius(4),
                Background = new SolidColorBrush(Color.FromArgb(28, 220, 38, 38)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(100, 220, 38, 38)),
                BorderThickness = new Thickness(1),
                Child = new TextBox
                {
                    Text = message,
                    IsReadOnly = true,
                    BorderThickness = new Thickness(0),
                    Background = Brushes.Transparent,
                    Foreground = Foreground,
                    TextWrapping = TextWrapping.Wrap
                }
            });
            ScrollToBottom();
        }

        private static Button MakeSmallButton(string text)
        {
            return new Button
            {
                Content = text,
                Padding = new Thickness(7, 2, 7, 2),
                Margin = new Thickness(0, 0, 4, 0),
                FontSize = 11
            };
        }

        private void ScrollToBottom()
        {
            ChatScrollViewer.ScrollToEnd();
        }
    }
}
