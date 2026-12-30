using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text.Editor;
using Newtonsoft.Json.Linq;
using OpenAiStudioVS.Completion;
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

        private ChatSessionRecord _currentSession;
        private string _currentSolutionRoot = string.Empty;
        private string _currentSolutionKey = "(global)";
        private List<string> _cachedSolutionFiles = new List<string>();
        private DateTime _solutionFilesLoadedAtUtc = DateTime.MinValue;
        private bool _isLoadingSolutionFiles;
        private bool _sessionInitialized;

        private List<PromptSuggestionItem> _currentSuggestions = new List<PromptSuggestionItem>();
        private int _activeTriggerStart = -1;
        private int _activeTriggerLength = 0;
        private bool _suppressSuggestUpdate;
        private bool _isRefreshingHistoryList;
        private string _renameTargetSessionId = string.Empty;

        private CancellationTokenSource _activeCts;
        private bool _isLoadingProfiles;
        private bool _isBusy;
        private bool _eventsHooked;

        public ChatToolWindowControl()
        {
            InitializeComponent();
            RefreshProfilesCombo();
            UpdateModeUi();

            ModelProfile active = SettingsStore.Instance.GetActiveProfile();
            _currentSession = ChatSessionStore.Instance.CreateNewSession(
                _currentSolutionKey,
                GetCurrentModeTag(),
                active == null ? string.Empty : active.Id);
            UpdateSessionHeaderUi();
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
            if (!_sessionInitialized)
            {
                _sessionInitialized = true;
                _ = InitializeWorkspaceAndSessionAsync();
            }
            else
            {
                RefreshHistoryCountAndList();
            }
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

        private async Task InitializeWorkspaceAndSessionAsync()
        {
            try
            {
                string root = await EditorService.GetSolutionRootAsync();
                _currentSolutionRoot = root ?? string.Empty;
                _currentSolutionKey = ChatSessionStore.NormalizeSolutionKey(_currentSolutionRoot);

                string lastId = ChatSessionStore.Instance.GetLastActiveSessionId();
                ChatSessionRecord restored = string.IsNullOrEmpty(lastId) ? null : ChatSessionStore.Instance.LoadSession(lastId);
                if (restored != null && restored.Messages != null && restored.Messages.Count > 0)
                {
                    _currentSession = restored;
                    _history.Clear();
                    _history.AddRange(restored.Messages);
                    SetModeCombo(restored.Mode);
                    RenderSessionToUi(_currentSession);
                    StatusTextBlock.Text = "已恢复上次会话（" + restored.Messages.Count + " 条消息）";
                }
                else
                {
                    _currentSession.SolutionKey = _currentSolutionKey;
                }

                UpdateSessionHeaderUi();
                RefreshHistoryCountAndList();
                WarmSolutionFilesInBackground(true);
            }
            catch (Exception ex)
            {
                OutputLogger.Error("Sessions", "Failed to initialize session store.", ex);
            }
        }

        private void WarmSolutionFilesInBackground(bool forceRefresh)
        {
            if (_isLoadingSolutionFiles || string.IsNullOrWhiteSpace(_currentSolutionRoot))
            {
                return;
            }

            if (!forceRefresh && (DateTime.UtcNow - _solutionFilesLoadedAtUtc).TotalSeconds < 15)
            {
                return;
            }

            _isLoadingSolutionFiles = true;
            string root = _currentSolutionRoot;
            _ = System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    List<string> files = WorkspaceToolExecutor.ListRelativeFiles(root, 400);
                    _ = Dispatcher.BeginInvoke(new Action(() =>
                    {
                        _cachedSolutionFiles = files;
                        _solutionFilesLoadedAtUtc = DateTime.UtcNow;
                        _isLoadingSolutionFiles = false;
                    }));
                }
                catch
                {
                    _isLoadingSolutionFiles = false;
                }
            });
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
            if (_currentSession != null)
            {
                _currentSession.Mode = GetCurrentModeTag();
            }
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
            return string.Equals(GetCurrentModeTag(), "agent", StringComparison.OrdinalIgnoreCase);
        }

        private string GetCurrentModeTag()
        {
            ComboBoxItem item = ModeComboBox == null ? null : ModeComboBox.SelectedItem as ComboBoxItem;
            string tag = item == null ? null : item.Tag as string;
            return string.Equals(tag, "agent", StringComparison.OrdinalIgnoreCase) ? "agent" : "chat";
        }

        private void SetModeCombo(string mode)
        {
            if (ModeComboBox == null)
            {
                return;
            }
            ModeComboBox.SelectedIndex = string.Equals(mode, "agent", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            UpdateModeUi();
        }

        // ---------------------- Multi-Session Management ----------------------

        private void OnHistoryToggleClick(object sender, RoutedEventArgs e)
        {
            if (HistoryPanelBorder.Visibility == Visibility.Visible)
            {
                HistoryPanelBorder.Visibility = Visibility.Collapsed;
                InlineRenamePanel.Visibility = Visibility.Collapsed;
            }
            else
            {
                RefreshHistoryCountAndList();
                HistoryPanelBorder.Visibility = Visibility.Visible;
            }
        }

        private void OnHistorySearchTextChanged(object sender, TextChangedEventArgs e)
        {
            RefreshHistoryCountAndList();
        }

        private void OnHistoryFilterChanged(object sender, RoutedEventArgs e)
        {
            RefreshHistoryCountAndList();
        }

        private void RefreshHistoryCountAndList()
        {
            if (HistoryToggleButton == null || SessionsListBox == null)
            {
                return;
            }

            List<ChatSessionSummary> allSessions = ChatSessionStore.Instance.ListSessions(null, null);
            HistoryToggleButton.Content = "历史 (" + allSessions.Count + ")";

            string solutionFilter = CurrentSolutionOnlyCheckBox.IsChecked == true ? _currentSolutionKey : null;
            string query = HistorySearchTextBox.Text ?? string.Empty;
            List<ChatSessionSummary> filtered = ChatSessionStore.Instance.ListSessions(solutionFilter, query);

            _isRefreshingHistoryList = true;
            try
            {
                SessionsListBox.Items.Clear();
                int selectedIdx = -1;
                for (int i = 0; i < filtered.Count; i++)
                {
                    SessionsListBox.Items.Add(filtered[i]);
                    if (_currentSession != null && string.Equals(filtered[i].Id, _currentSession.Id, StringComparison.OrdinalIgnoreCase))
                    {
                        selectedIdx = i;
                    }
                }
                SessionsListBox.SelectedIndex = selectedIdx;
            }
            finally
            {
                _isRefreshingHistoryList = false;
            }
        }

        private void OnSessionsListSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isRefreshingHistoryList)
            {
                return;
            }

            ChatSessionSummary summary = SessionsListBox.SelectedItem as ChatSessionSummary;
            if (summary == null)
            {
                return;
            }

            if (_currentSession != null && string.Equals(summary.Id, _currentSession.Id, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            SwitchToSession(summary.Id);
        }

        private void SwitchToSession(string sessionId)
        {
            ChatSessionRecord loaded = ChatSessionStore.Instance.LoadSession(sessionId);
            if (loaded == null)
            {
                StatusTextBlock.Text = "无法加载所选会话。";
                return;
            }

            if (_isBusy)
            {
                CancelActiveRequest();
            }

            _currentSession = loaded;
            _history.Clear();
            _history.AddRange(loaded.Messages);
            SetModeCombo(loaded.Mode);
            RenderSessionToUi(_currentSession);
            ChatSessionStore.Instance.SetLastActiveSessionId(loaded.Id);
            UpdateSessionHeaderUi();
            HistoryPanelBorder.Visibility = Visibility.Collapsed;
            InlineRenamePanel.Visibility = Visibility.Collapsed;
            StatusTextBlock.Text = "已切换至会话：" + loaded.Title;
        }

        private void OnRenameSessionClick(object sender, RoutedEventArgs e)
        {
            if (_currentSession == null)
            {
                return;
            }

            HistoryPanelBorder.Visibility = Visibility.Visible;
            OpenInlineRename(_currentSession.Id, _currentSession.Title);
        }

        private void OnHistoryRenameClick(object sender, RoutedEventArgs e)
        {
            ChatSessionSummary selected = SessionsListBox.SelectedItem as ChatSessionSummary;
            string targetId = selected != null ? selected.Id : (_currentSession == null ? string.Empty : _currentSession.Id);
            string targetTitle = selected != null ? selected.Title : (_currentSession == null ? string.Empty : _currentSession.Title);
            if (string.IsNullOrEmpty(targetId))
            {
                return;
            }
            OpenInlineRename(targetId, targetTitle);
        }

        private void OpenInlineRename(string sessionId, string currentTitle)
        {
            _renameTargetSessionId = sessionId;
            RenameInputTextBox.Text = currentTitle ?? string.Empty;
            InlineRenamePanel.Visibility = Visibility.Visible;
            RenameInputTextBox.Focus();
            RenameInputTextBox.SelectAll();
        }

        private void OnRenameInputKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                CommitInlineRename();
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                InlineRenamePanel.Visibility = Visibility.Collapsed;
            }
        }

        private void OnConfirmRenameClick(object sender, RoutedEventArgs e)
        {
            CommitInlineRename();
        }

        private void OnCancelRenameClick(object sender, RoutedEventArgs e)
        {
            InlineRenamePanel.Visibility = Visibility.Collapsed;
        }

        private void CommitInlineRename()
        {
            string title = (RenameInputTextBox.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(title) || string.IsNullOrEmpty(_renameTargetSessionId))
            {
                InlineRenamePanel.Visibility = Visibility.Collapsed;
                return;
            }

            if (_currentSession != null && string.Equals(_currentSession.Id, _renameTargetSessionId, StringComparison.OrdinalIgnoreCase))
            {
                _currentSession.Title = title;
                if (_history.Count > 0)
                {
                    ChatSessionStore.Instance.SaveSession(_currentSession);
                }
                UpdateSessionHeaderUi();
            }
            else
            {
                ChatSessionStore.Instance.RenameSession(_renameTargetSessionId, title);
            }

            InlineRenamePanel.Visibility = Visibility.Collapsed;
            RefreshHistoryCountAndList();
            StatusTextBlock.Text = "已重命名为：" + title;
        }

        private void OnHistoryDeleteClick(object sender, RoutedEventArgs e)
        {
            ChatSessionSummary selected = SessionsListBox.SelectedItem as ChatSessionSummary;
            if (selected == null)
            {
                return;
            }

            ChatSessionStore.Instance.DeleteSession(selected.Id);
            if (_currentSession != null && string.Equals(_currentSession.Id, selected.Id, StringComparison.OrdinalIgnoreCase))
            {
                StartNewSessionInternal();
            }

            RefreshHistoryCountAndList();
            StatusTextBlock.Text = "已删除会话：" + selected.Title;
        }

        private void StartNewSessionInternal()
        {
            if (_isBusy)
            {
                CancelActiveRequest();
            }

            _history.Clear();
            ModelProfile active = SettingsStore.Instance.GetActiveProfile();
            _currentSession = ChatSessionStore.Instance.CreateNewSession(
                _currentSolutionKey,
                GetCurrentModeTag(),
                active == null ? string.Empty : active.Id);
            ChatSessionStore.Instance.SetLastActiveSessionId(string.Empty);
            UpdateSessionHeaderUi();
            MessagesPanel.Children.Clear();
            AppendWelcomeCard();
            RefreshHistoryCountAndList();
            StatusTextBlock.Text = "已开始新会话";
        }

        private void PersistCurrentSession()
        {
            if (_currentSession == null)
            {
                return;
            }

            ModelProfile active = SettingsStore.Instance.GetActiveProfile();
            _currentSession.SolutionKey = _currentSolutionKey;
            _currentSession.Mode = GetCurrentModeTag();
            _currentSession.ProfileId = active == null ? string.Empty : active.Id;
            _currentSession.Messages = new List<ChatMessage>(_history);
            ChatSessionStore.Instance.SaveSession(_currentSession);
            UpdateSessionHeaderUi();
            RefreshHistoryCountAndList();
        }

        private void UpdateSessionHeaderUi()
        {
            if (SessionTitleTextBlock != null)
            {
                string title = _currentSession == null || string.IsNullOrWhiteSpace(_currentSession.Title)
                    ? "新会话"
                    : _currentSession.Title;
                SessionTitleTextBlock.Text = "会话：" + title;
            }
        }

        private void RenderSessionToUi(ChatSessionRecord session)
        {
            MessagesPanel.Children.Clear();
            if (session == null || session.Messages == null || session.Messages.Count == 0)
            {
                AppendWelcomeCard();
                return;
            }

            for (int i = 0; i < session.Messages.Count; i++)
            {
                ChatMessage msg = session.Messages[i];
                if (msg == null)
                {
                    continue;
                }

                if (string.Equals(msg.Role, "user", StringComparison.OrdinalIgnoreCase))
                {
                    string display = string.IsNullOrWhiteSpace(msg.DisplayText) ? msg.Content : msg.DisplayText;
                    AppendUserCard(display, msg.ContextBadge);
                }
                else if (string.Equals(msg.Role, "assistant", StringComparison.OrdinalIgnoreCase))
                {
                    string model = string.IsNullOrWhiteSpace(msg.ModelName) ? "AI" : msg.ModelName;
                    AssistantCardRefs card = CreateStreamingAssistantCard(model);
                    FinalizeAssistantCard(card, msg.ReasoningContent, msg.Content);
                }
                else if (string.Equals(msg.Role, "tool", StringComparison.OrdinalIgnoreCase))
                {
                    var call = new ToolCallInfo
                    {
                        Id = msg.ToolCallId ?? string.Empty,
                        Name = string.IsNullOrWhiteSpace(msg.Name) ? "tool" : msg.Name,
                        Arguments = string.Empty
                    };
                    AppendToolCallBadge(call, msg.Content ?? string.Empty);
                }
            }

            ScrollToBottom();
        }

        private void OnNewChatClick(object sender, RoutedEventArgs e)
        {
            StartNewSessionInternal();
        }

        private void OnSettingsClick(object sender, RoutedEventArgs e)
        {
            var window = new SettingsWindow();
            window.Owner = Window.GetWindow(this);
            window.ShowDialog();
            RefreshProfilesCombo();
        }

        // ---------------------- Slash Commands & @ Mentions ----------------------

        private void OnQuickSlashClick(object sender, RoutedEventArgs e)
        {
            PromptTextBox.Text = "/";
            PromptTextBox.CaretIndex = 1;
            PromptTextBox.Focus();
        }

        private void OnQuickMentionClick(object sender, RoutedEventArgs e)
        {
            WarmSolutionFilesInBackground(false);
            string text = PromptTextBox.Text ?? string.Empty;
            int caret = PromptTextBox.CaretIndex;
            string prefix = (caret > 0 && !char.IsWhiteSpace(text[caret - 1])) ? " @" : "@";
            PromptTextBox.Text = text.Insert(caret, prefix);
            PromptTextBox.CaretIndex = caret + prefix.Length;
            PromptTextBox.Focus();
        }

        private void OnQuickExplainClick(object sender, RoutedEventArgs e)
        {
            InsertAndFocusQuickCommand("/explain ");
        }

        private void OnQuickFixClick(object sender, RoutedEventArgs e)
        {
            InsertAndFocusQuickCommand("/fix ");
        }

        private void OnQuickRefactorClick(object sender, RoutedEventArgs e)
        {
            InsertAndFocusQuickCommand("/refactor ");
        }

        private void OnQuickTestsClick(object sender, RoutedEventArgs e)
        {
            InsertAndFocusQuickCommand("/tests ");
        }

        private void OnQuickReviewClick(object sender, RoutedEventArgs e)
        {
            InsertAndFocusQuickCommand("/review ");
        }

        private void InsertAndFocusQuickCommand(string cmd)
        {
            _suppressSuggestUpdate = true;
            try
            {
                HideSuggestPopup();
                PromptTextBox.Text = cmd;
                PromptTextBox.CaretIndex = cmd.Length;
            }
            finally
            {
                _suppressSuggestUpdate = false;
            }
            PromptTextBox.Focus();
        }

        private void OnPromptTextChanged(object sender, TextChangedEventArgs e)
        {
            if (_suppressSuggestUpdate)
            {
                return;
            }

            UpdateSuggestionsForInput();
        }

        private void UpdateSuggestionsForInput()
        {
            string text = PromptTextBox.Text ?? string.Empty;
            int caret = Math.Max(0, Math.Min(PromptTextBox.CaretIndex, text.Length));
            if (text.Length == 0)
            {
                HideSuggestPopup();
                return;
            }

            // Slash command palette: active when first non-empty line starts with '/' before any newline.
            string firstLine = text;
            int newlineIdx = text.IndexOf('\n');
            if (newlineIdx >= 0)
            {
                firstLine = text.Substring(0, newlineIdx);
            }

            if (caret <= firstLine.Length && firstLine.StartsWith("/", StringComparison.Ordinal))
            {
                string beforeCaret = firstLine.Substring(0, caret);
                if (beforeCaret.IndexOf(' ') < 0 ||
                    beforeCaret.StartsWith("/mode ", StringComparison.OrdinalIgnoreCase))
                {
                    List<PromptSuggestionItem> cmds = SlashCommandRegistry.MatchSlashCommands(beforeCaret);
                    ShowSuggestions(cmds, 0, beforeCaret.Length, "斜杠指令（↑↓ 选择，Tab 补全，Enter 执行，Esc 关闭）");
                    return;
                }
            }

            // @ context/file mentions: scan backward from caret to start of token.
            int tokenStart = caret;
            while (tokenStart > 0 && !char.IsWhiteSpace(text[tokenStart - 1]))
            {
                tokenStart--;
            }

            string token = text.Substring(tokenStart, caret - tokenStart);
            if (token.StartsWith("@", StringComparison.Ordinal))
            {
                WarmSolutionFilesInBackground(false);
                string afterAt = token.Substring(1);
                List<PromptSuggestionItem> mentions = SlashCommandRegistry.MatchMentions(afterAt, _cachedSolutionFiles);
                ShowSuggestions(mentions, tokenStart, token.Length, "上下文与文件引用（↑↓ 选择，Tab/Enter 插入，Esc 关闭）");
                return;
            }

            HideSuggestPopup();
        }

        private void ShowSuggestions(List<PromptSuggestionItem> items, int triggerStart, int triggerLength, string header)
        {
            if (items == null || items.Count == 0)
            {
                HideSuggestPopup();
                return;
            }

            _currentSuggestions = items;
            _activeTriggerStart = triggerStart;
            _activeTriggerLength = triggerLength;
            SuggestHeaderTextBlock.Text = header;
            SuggestListBox.Items.Clear();
            for (int i = 0; i < items.Count; i++)
            {
                SuggestListBox.Items.Add(items[i]);
            }
            SuggestListBox.SelectedIndex = 0;
            SuggestPopupBorder.Visibility = Visibility.Visible;
        }

        private void HideSuggestPopup()
        {
            _currentSuggestions = new List<PromptSuggestionItem>();
            _activeTriggerStart = -1;
            _activeTriggerLength = 0;
            if (SuggestPopupBorder != null)
            {
                SuggestPopupBorder.Visibility = Visibility.Collapsed;
            }
        }

        private void OnSuggestItemClick(object sender, MouseButtonEventArgs e)
        {
            if (SuggestListBox.SelectedItem is PromptSuggestionItem)
            {
                ApplySelectedSuggestion(true);
            }
        }

        private void ApplySelectedSuggestion(bool executeIfImmediate)
        {
            PromptSuggestionItem selected = SuggestListBox.SelectedItem as PromptSuggestionItem;
            if (selected == null)
            {
                HideSuggestPopup();
                return;
            }

            string text = PromptTextBox.Text ?? string.Empty;
            int start = Math.Max(0, Math.Min(_activeTriggerStart, text.Length));
            int len = Math.Max(0, Math.Min(_activeTriggerLength, text.Length - start));
            string updated = text.Substring(0, start) + selected.InsertText + text.Substring(start + len);
            int nextCaret = start + selected.InsertText.Length;

            _suppressSuggestUpdate = true;
            try
            {
                HideSuggestPopup();
                PromptTextBox.Text = updated;
                PromptTextBox.CaretIndex = Math.Min(nextCaret, updated.Length);
            }
            finally
            {
                _suppressSuggestUpdate = false;
            }

            PromptTextBox.Focus();

            if (executeIfImmediate && selected.ExecuteImmediately && !_isBusy)
            {
                _ = SendCurrentPromptAsync();
            }
        }

        private void OnPromptPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (SuggestPopupBorder.Visibility == Visibility.Visible && SuggestListBox.Items.Count > 0)
            {
                if (e.Key == Key.Down)
                {
                    e.Handled = true;
                    int next = (SuggestListBox.SelectedIndex + 1) % SuggestListBox.Items.Count;
                    SuggestListBox.SelectedIndex = next;
                    SuggestListBox.ScrollIntoView(SuggestListBox.SelectedItem);
                    return;
                }
                if (e.Key == Key.Up)
                {
                    e.Handled = true;
                    int prev = SuggestListBox.SelectedIndex <= 0 ? SuggestListBox.Items.Count - 1 : SuggestListBox.SelectedIndex - 1;
                    SuggestListBox.SelectedIndex = prev;
                    SuggestListBox.ScrollIntoView(SuggestListBox.SelectedItem);
                    return;
                }
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    HideSuggestPopup();
                    return;
                }
                if (e.Key == Key.Tab)
                {
                    e.Handled = true;
                    ApplySelectedSuggestion(false);
                    return;
                }
                if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
                {
                    e.Handled = true;
                    ApplySelectedSuggestion(true);
                    return;
                }
            }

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

            await ExecuteConversationTurnAsync(prompt, prompt, docContext, true, false, false, new List<string>());
        }

        private async Task SendCurrentPromptAsync()
        {
            HideSuggestPopup();
            string rawInput = (PromptTextBox.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(rawInput))
            {
                return;
            }

            _suppressSuggestUpdate = true;
            try { PromptTextBox.Clear(); }
            finally { _suppressSuggestUpdate = false; }

            // 1. Handle built-in IDE action slash commands locally.
            if (await TryHandleActionSlashCommandAsync(rawInput))
            {
                return;
            }

            // 2. Detect @ mentions and workspace files.
            bool mentionActiveFile = rawInput.IndexOf("@file ", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                     rawInput.EndsWith("@file", StringComparison.OrdinalIgnoreCase);
            bool mentionSelection = rawInput.IndexOf("@selection", StringComparison.OrdinalIgnoreCase) >= 0;
            bool mentionWorkspace = rawInput.IndexOf("@workspace", StringComparison.OrdinalIgnoreCase) >= 0;
            List<string> mentionedFiles = SlashCommandRegistry.ExtractMentionedFilePaths(rawInput);

            // 3. Expand prompt template slash commands (/explain, /fix, /refactor, /tests, /doc, /review).
            string wirePrompt = rawInput;
            bool forceIncludeCtx = mentionActiveFile || mentionSelection;
            if (SlashCommandRegistry.TryExpandPromptCommand(rawInput, out string expanded, out bool cmdForceCtx))
            {
                wirePrompt = expanded;
                forceIncludeCtx = forceIncludeCtx || cmdForceCtx;
            }

            await ExecuteConversationTurnAsync(
                rawInput,
                wirePrompt,
                null,
                forceIncludeCtx,
                mentionActiveFile,
                mentionWorkspace,
                mentionedFiles);
        }

        private async Task<bool> TryHandleActionSlashCommandAsync(string input)
        {
            if (!input.StartsWith("/", StringComparison.Ordinal))
            {
                return false;
            }

            string lower = input.Trim().ToLowerInvariant();
            if (lower == "/new")
            {
                StartNewSessionInternal();
                return true;
            }
            if (lower == "/clear")
            {
                _history.Clear();
                MessagesPanel.Children.Clear();
                AppendWelcomeCard();
                if (_currentSession != null)
                {
                    _currentSession.Messages.Clear();
                    if (ChatSessionStore.Instance.LoadSession(_currentSession.Id) != null)
                    {
                        ChatSessionStore.Instance.SaveSession(_currentSession);
                    }
                }
                RefreshHistoryCountAndList();
                StatusTextBlock.Text = "已清空当前会话";
                return true;
            }
            if (lower == "/history")
            {
                OnHistoryToggleClick(this, new RoutedEventArgs());
                return true;
            }
            if (lower == "/mode chat")
            {
                SetModeCombo("chat");
                AppendInfoCard("已切换到：对话模式 (Chat)");
                return true;
            }
            if (lower == "/mode agent")
            {
                SetModeCombo("agent");
                AppendInfoCard("已切换到：智能体模式 (Agent 工具调用)");
                return true;
            }
            if (lower == "/settings")
            {
                OnSettingsClick(this, new RoutedEventArgs());
                return true;
            }
            if (lower == "/model" || lower.StartsWith("/model ", StringComparison.Ordinal))
            {
                HandleModelSlashCommand(input);
                return true;
            }
            if (lower == "/edit")
            {
                ActiveDocumentContext ctx = await EditorService.GetActiveDocumentContextAsync();
                if (ctx == null)
                {
                    AppendInfoCard("请先在编辑器中打开一个代码文件。");
                }
                else
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    var win = new InlineEditWindow(ctx);
                    win.Show();
                }
                return true;
            }
            if (lower == "/complete")
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                IWpfTextView view = EditorService.GetActiveWpfTextViewOnUIThread();
                if (view != null && ViewFilter.ShouldAttach(view, "SlashCommand.Complete"))
                {
                    SuggestionSession.GetOrCreate(view).TriggerManual();
                    AppendInfoCard("已在当前光标位置触发代码补全。");
                }
                else
                {
                    AppendInfoCard("未检测到可编辑的代码视图。");
                }
                return true;
            }
            if (lower == "/help")
            {
                AppendInfoCard(SlashCommandRegistry.BuildHelpMarkdown());
                return true;
            }

            return false;
        }

        private void HandleModelSlashCommand(string rawInput)
        {
            string query = rawInput.Length > 6 ? rawInput.Substring(6).Trim() : string.Empty;
            PluginSettings settings = SettingsStore.Instance.Current;
            if (string.IsNullOrEmpty(query))
            {
                var sb = new StringBuilder();
                sb.AppendLine("当前可用模型配置（输入 `/model 关键词` 快速切换）：");
                for (int i = 0; i < settings.Profiles.Count; i++)
                {
                    ModelProfile p = settings.Profiles[i];
                    string mark = string.Equals(p.Id, settings.ActiveProfileId, StringComparison.OrdinalIgnoreCase) ? " [当前]" : string.Empty;
                    sb.AppendLine("• " + p.Name + " (" + p.ChatModel + ")" + mark);
                }
                AppendInfoCard(sb.ToString().TrimEnd());
                return;
            }

            for (int i = 0; i < settings.Profiles.Count; i++)
            {
                ModelProfile p = settings.Profiles[i];
                if ((p.Name ?? string.Empty).IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    (p.ChatModel ?? string.Empty).IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    SettingsStore.Instance.SetActiveProfile(p.Id);
                    RefreshProfilesCombo();
                    AppendInfoCard("已切换模型配置为：" + p.Name + " (" + p.ChatModel + ")");
                    return;
                }
            }

            AppendInfoCard("未找到匹配“" + query + "”的模型配置。");
        }

        private async Task ExecuteConversationTurnAsync(
            string displayText,
            string promptText,
            ActiveDocumentContext suppliedCtx,
            bool forceIncludeCtx,
            bool forceIncludeFile,
            bool includeWorkspace,
            List<string> mentionedFiles)
        {
            PluginSettings settings = SettingsStore.Instance.Current;
            ModelProfile profile = settings.GetActiveProfile();
            if (profile == null)
            {
                AppendErrorCard("未找到可用的模型配置，请先点击“设置”添加模型或第三方网关。");
                return;
            }

            bool includeFile = forceIncludeFile || forceIncludeCtx || IncludeFileCheckBox.IsChecked == true;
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

            string solutionRoot = _currentSolutionRoot;
            if (string.IsNullOrWhiteSpace(solutionRoot))
            {
                solutionRoot = await EditorService.GetSolutionRootAsync();
                _currentSolutionRoot = solutionRoot ?? string.Empty;
                _currentSolutionKey = ChatSessionStore.NormalizeSolutionKey(_currentSolutionRoot);
            }

            string extraContext = await BuildExtraMentionContextAsync(solutionRoot, includeWorkspace, mentionedFiles);
            string wireContent = BuildUserMessageWithContext(promptText, ctx, includeFile, includeSelection, extraContext);
            string badge = BuildContextBadge(ctx, includeFile, includeSelection, includeWorkspace, mentionedFiles);
            AppendUserCard(displayText, badge);

            _history.Add(new ChatMessage
            {
                Role = "user",
                Content = wireContent,
                DisplayText = displayText,
                ContextBadge = badge
            });
            PersistCurrentSession();

            SetBusy(true);
            _activeCts = new CancellationTokenSource();
            CancellationToken ct = _activeCts.Token;

            try
            {
                bool agentMode = IsAgentMode();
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
                        ToolCalls = turn.ToolCalls,
                        ModelName = profile.ChatModel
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

                PersistCurrentSession();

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
                PersistCurrentSession();
                AppendInfoCard("已停止当前生成。");
                StatusTextBlock.Text = "已停止";
            }
            catch (Exception ex)
            {
                PersistCurrentSession();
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

        private async Task<string> BuildExtraMentionContextAsync(
            string solutionRoot,
            bool includeWorkspace,
            List<string> mentionedFiles)
        {
            var sb = new StringBuilder();
            if (includeWorkspace && !string.IsNullOrWhiteSpace(solutionRoot))
            {
                List<string> files = WorkspaceToolExecutor.ListRelativeFiles(solutionRoot, 200);
                if (files.Count > 0)
                {
                    sb.AppendLine("当前解决方案文件列表（共 " + files.Count + " 项，最多显示 200 项）：");
                    for (int i = 0; i < files.Count; i++)
                    {
                        sb.AppendLine("- " + files[i].Replace('\\', '/'));
                    }
                    sb.AppendLine();
                }
            }

            if (mentionedFiles != null && mentionedFiles.Count > 0 && !string.IsNullOrWhiteSpace(solutionRoot))
            {
                for (int i = 0; i < mentionedFiles.Count; i++)
                {
                    string rel = mentionedFiles[i];
                    string fullPath = null;
                    try
                    {
                        fullPath = System.IO.Path.GetFullPath(System.IO.Path.Combine(solutionRoot, rel));
                    }
                    catch
                    {
                        continue;
                    }

                    string content = await EditorService.ReadOpenBufferTextAsync(fullPath);
                    if (content == null)
                    {
                        content = WorkspaceToolExecutor.TryReadSafeFile(solutionRoot, rel, 16000);
                    }

                    if (!string.IsNullOrEmpty(content))
                    {
                        sb.AppendLine("引用文件（" + rel + "）：");
                        sb.AppendLine("```");
                        sb.AppendLine(content);
                        sb.AppendLine("```");
                        sb.AppendLine();
                    }
                }
            }

            return sb.ToString();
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
            bool includeSelection,
            string extraContext)
        {
            var sb = new StringBuilder();
            if (!string.IsNullOrEmpty(extraContext))
            {
                sb.Append(extraContext);
            }

            if (ctx != null)
            {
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
            }

            sb.Append(prompt);
            return sb.ToString();
        }

        private static string BuildContextBadge(
            ActiveDocumentContext ctx,
            bool includeFile,
            bool includeSelection,
            bool includeWorkspace,
            List<string> mentionedFiles)
        {
            var parts = new List<string>();
            if (ctx != null)
            {
                if (includeSelection && !string.IsNullOrWhiteSpace(ctx.SelectedText))
                {
                    parts.Add("已附带选中代码");
                }
                if (includeFile && !string.IsNullOrWhiteSpace(ctx.FullText))
                {
                    parts.Add("已附带文件 " + ctx.RelativePath);
                }
            }
            if (includeWorkspace)
            {
                parts.Add("@workspace");
            }
            if (mentionedFiles != null)
            {
                for (int i = 0; i < mentionedFiles.Count; i++)
                {
                    parts.Add("@file:" + mentionedFiles[i]);
                }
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
                       "• 点击右上角“历史”查看、搜索、重命名或切换已自动保存的多会话记录。\n" +
                       "• 输入 `/` 弹出斜杠指令（/new /history /mode agent /explain /fix /refactor /tests /review /help）。\n" +
                       "• 输入 `@` 引用上下文或模糊匹配工作区文件（@file / @selection / @workspace / @file:路径）。\n" +
                       "• 快捷键：Ctrl+Alt+Y 对话 | Ctrl+Shift+Alt+K 内联修改 | Ctrl+Shift+Alt+L 触发补全 | Tab 接受灰字。",
                TextWrapping = TextWrapping.Wrap,
                Opacity = 0.82,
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
            string argsText = call.Arguments ?? string.Empty;
            string shortSummary = call.Name + (argsText.Length == 0 ? string.Empty : (" " + (argsText.Length > 100 ? argsText.Substring(0, 100) + "..." : argsText)));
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
            MessagesPanel.Children.Add(new TextBox
            {
                Text = message,
                IsReadOnly = true,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Foreground = Foreground,
                Opacity = 0.78,
                FontSize = 11,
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
                    _ = ExecuteConversationTurnAsync(
                        "继续生成",
                        "请从刚才中断的地方继续完成，不要重复已经输出的内容。",
                        null,
                        false,
                        false,
                        false,
                        new List<string>());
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
                    _ = ExecuteConversationTurnAsync(
                        "设为不限制 (0) 并继续",
                        "请从刚才中断的地方继续完成，不要重复已经输出的内容。",
                        null,
                        false,
                        false,
                        false,
                        new List<string>());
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
