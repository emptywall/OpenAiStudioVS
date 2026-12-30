using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.Win32;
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
        private readonly LlmClient _client = new LlmClient();
        private readonly List<ChatMessage> _history = new List<ChatMessage>();

        private ChatSessionRecord _currentSession;
        private string _currentSolutionRoot = string.Empty;
        private string _currentSolutionKey = "(global)";
        private List<string> _cachedSolutionDirs = new List<string>();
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
            UpdateShortcutHints();

            ModelProfile active = SettingsStore.Instance.GetActiveProfile();
            _currentSession = ChatSessionStore.Instance.CreateNewSession(
                _currentSolutionKey,
                GetCurrentModeTag(),
                active == null ? string.Empty : active.Id);
            UpdateSessionHeaderUi();
            UpdateTokenEstimateUi();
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
            UpdateShortcutHints();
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

        internal void Cleanup()
        {
            CancelActiveRequest();
            if (_eventsHooked)
            {
                SettingsStore.Instance.SettingsChanged -= OnSettingsChanged;
                _eventsHooked = false;
            }
        }

        private void OnSettingsChanged(object sender, EventArgs e)
        {
            _ = Dispatcher.BeginInvoke(new Action(() =>
            {
                RefreshProfilesCombo();
                UpdateShortcutHints();
            }));
        }

        private void UpdateShortcutHints()
        {
            ShortcutSettings s = SettingsStore.Instance.Current.Shortcuts ?? ShortcutSettings.CreateDefault();
            if (PromptTextBox != null)
            {
                PromptTextBox.ToolTip = s.SendWithCtrlEnter
                    ? "输入 / 查看指令，输入 @ 引用文件/错误列表/Git；Ctrl+Enter 发送，Enter 换行"
                    : "输入 / 查看指令，输入 @ 引用文件/错误列表/Git；Enter 发送，Shift+Enter 换行";
            }
            if (NewChatButton != null)
            {
                NewChatButton.ToolTip = "新建会话（/new" + FormatShortcutTipSuffix(s.NewSessionShortcut) + "）";
            }
            if (HistoryToggleButton != null)
            {
                HistoryToggleButton.ToolTip = "展开/收起历史会话列表（/history" + FormatShortcutTipSuffix(s.ToggleHistoryShortcut) + "）";
            }
            if (ExportSessionButton != null)
            {
                ExportSessionButton.ToolTip = "导出当前会话为 Markdown 文件（/export" + FormatShortcutTipSuffix(s.ExportMarkdownShortcut) + "）";
            }
            if (SettingsButton != null)
            {
                SettingsButton.ToolTip = "打开模型、自定义指令、快捷键与规则设置（/settings" + FormatShortcutTipSuffix(s.OpenSettingsShortcut) + "）";
            }
        }

        private static string FormatShortcutTipSuffix(string gesture)
        {
            return string.IsNullOrWhiteSpace(gesture) ? string.Empty : (" · " + gesture);
        }

        private void OnControlPreviewKeyDown(object sender, KeyEventArgs e)
        {
            // Do not intercept shortcuts while inline renaming or searching history.
            if ((RenameInputTextBox != null && RenameInputTextBox.IsFocused) ||
                (HistorySearchTextBox != null && HistorySearchTextBox.IsFocused))
            {
                return;
            }

            ShortcutSettings s = SettingsStore.Instance.Current.Shortcuts;
            if (s == null)
            {
                return;
            }

            if (ShortcutHelper.Matches(e, s.NewSessionShortcut))
            {
                e.Handled = true;
                StartNewSessionInternal();
            }
            else if (ShortcutHelper.Matches(e, s.ToggleHistoryShortcut))
            {
                e.Handled = true;
                OnHistoryToggleClick(this, new RoutedEventArgs());
            }
            else if (ShortcutHelper.Matches(e, s.ExportMarkdownShortcut))
            {
                e.Handled = true;
                OnExportSessionClick(this, new RoutedEventArgs());
            }
            else if (ShortcutHelper.Matches(e, s.SwitchModeShortcut))
            {
                e.Handled = true;
                string nextMode = IsAgentMode() ? "chat" : "agent";
                SetModeCombo(nextMode);
                StatusTextBlock.Text = "已切换到：" + (nextMode == "agent" ? "智能体 Agent" : "对话 Chat");
            }
            else if (ShortcutHelper.Matches(e, s.FocusInputShortcut))
            {
                e.Handled = true;
                PromptTextBox.Focus();
                PromptTextBox.CaretIndex = (PromptTextBox.Text ?? string.Empty).Length;
            }
            else if (ShortcutHelper.Matches(e, s.ClearSessionShortcut))
            {
                e.Handled = true;
                ClearCurrentSessionMessages();
            }
            else if (ShortcutHelper.Matches(e, s.OpenSettingsShortcut))
            {
                e.Handled = true;
                OpenSettingsWindow(0);
            }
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
                UpdateTokenEstimateUi();
                RefreshHistoryCountAndList();
                _ = WarmSolutionIndexAsync(true);
            }
            catch (Exception ex)
            {
                OutputLogger.Error("Sessions", "Failed to initialize session store.", ex);
            }
        }

        private async Task WarmSolutionIndexAsync(bool forceRefresh)
        {
            if (_isLoadingSolutionFiles)
            {
                return;
            }

            if (!forceRefresh &&
                !string.IsNullOrWhiteSpace(_currentSolutionRoot) &&
                (DateTime.UtcNow - _solutionFilesLoadedAtUtc).TotalSeconds < 15)
            {
                return;
            }

            _isLoadingSolutionFiles = true;
            try
            {
                string root = _currentSolutionRoot;
                if (string.IsNullOrWhiteSpace(root) || forceRefresh)
                {
                    string detected = await EditorService.GetSolutionRootAsync();
                    if (!string.IsNullOrWhiteSpace(detected))
                    {
                        root = detected;
                        _currentSolutionRoot = detected;
                        _currentSolutionKey = ChatSessionStore.NormalizeSolutionKey(detected);
                    }
                }

                if (string.IsNullOrWhiteSpace(root))
                {
                    _isLoadingSolutionFiles = false;
                    return;
                }

                string targetRoot = root;
                await System.Threading.Tasks.Task.Run(() =>
                {
                    List<string> dirs = WorkspaceToolExecutor.ListRelativeDirectories(targetRoot, 300);
                    List<string> files = WorkspaceToolExecutor.ListRelativeFiles(targetRoot, 600);
                    _ = Dispatcher.BeginInvoke(new Action(() =>
                    {
                        _cachedSolutionDirs = dirs;
                        _cachedSolutionFiles = files;
                        _solutionFilesLoadedAtUtc = DateTime.UtcNow;
                        _isLoadingSolutionFiles = false;

                        if (PromptTextBox != null &&
                            (PromptTextBox.Text ?? string.Empty).IndexOf('@') >= 0)
                        {
                            UpdateSuggestionsForInput();
                        }
                    }));
                }).ConfigureAwait(false);
            }
            catch
            {
                _isLoadingSolutionFiles = false;
            }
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
            return string.Equals(tag, "chat", StringComparison.OrdinalIgnoreCase) ? "chat" : "agent";
        }

        private void SetModeCombo(string mode)
        {
            if (ModeComboBox == null)
            {
                return;
            }
            ModeComboBox.SelectedIndex = string.Equals(mode, "chat", StringComparison.OrdinalIgnoreCase) ? 0 : 1;
            UpdateModeUi();
        }

        // ---------------------- Multi-Session Management & Markdown Export ----------------------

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
            UpdateTokenEstimateUi();
            HistoryPanelBorder.Visibility = Visibility.Collapsed;
            InlineRenamePanel.Visibility = Visibility.Collapsed;
            StatusTextBlock.Text = "已切换至会话：" + loaded.Title;
        }

        private void OnExportSessionClick(object sender, RoutedEventArgs e)
        {
            ExportSessionToMarkdownFile(BuildSnapshotOfCurrentSession());
        }

        private void OnCopySessionMdClick(object sender, RoutedEventArgs e)
        {
            CopySessionMarkdownToClipboard(BuildSnapshotOfCurrentSession());
        }

        private void OnHistoryExportClick(object sender, RoutedEventArgs e)
        {
            ChatSessionSummary selected = SessionsListBox.SelectedItem as ChatSessionSummary;
            ChatSessionRecord target;
            if (selected != null && (_currentSession == null || !string.Equals(selected.Id, _currentSession.Id, StringComparison.OrdinalIgnoreCase)))
            {
                target = ChatSessionStore.Instance.LoadSession(selected.Id);
            }
            else
            {
                target = BuildSnapshotOfCurrentSession();
            }

            ExportSessionToMarkdownFile(target);
        }

        private ChatSessionRecord BuildSnapshotOfCurrentSession()
        {
            if (_currentSession == null)
            {
                return null;
            }

            return new ChatSessionRecord
            {
                Id = _currentSession.Id,
                Title = _currentSession.Title,
                SolutionKey = _currentSolutionKey,
                Mode = GetCurrentModeTag(),
                ProfileId = _currentSession.ProfileId,
                CreatedAtUtc = _currentSession.CreatedAtUtc,
                UpdatedAtUtc = DateTime.UtcNow,
                Messages = new List<ChatMessage>(_history)
            };
        }

        private void ExportSessionToMarkdownFile(ChatSessionRecord session)
        {
            if (session == null || session.Messages == null || session.Messages.Count == 0)
            {
                StatusTextBlock.Text = "当前会话暂无内容可导出。";
                return;
            }

            try
            {
                var dlg = new SaveFileDialog
                {
                    Title = "导出会话为 Markdown",
                    Filter = "Markdown 文件 (*.md)|*.md|所有文件 (*.*)|*.*",
                    DefaultExt = ".md",
                    FileName = ChatSessionStore.BuildSafeMarkdownFileName(session.Title)
                };

                bool? ok = dlg.ShowDialog(Window.GetWindow(this));
                if (ok != true || string.IsNullOrWhiteSpace(dlg.FileName))
                {
                    return;
                }

                string markdown = ChatSessionStore.ExportToMarkdown(session);
                File.WriteAllText(dlg.FileName, markdown, new UTF8Encoding(false));
                StatusTextBlock.Text = "已导出 Markdown：" + Path.GetFileName(dlg.FileName);
                AppendInfoCard("已将当前会话导出至：\n" + dlg.FileName);
            }
            catch (Exception ex)
            {
                OutputLogger.Error("Export", "Failed to export session to Markdown.", ex);
                AppendErrorCard("导出 Markdown 失败：" + ex.Message);
            }
        }

        private void CopySessionMarkdownToClipboard(ChatSessionRecord session)
        {
            if (session == null || session.Messages == null || session.Messages.Count == 0)
            {
                StatusTextBlock.Text = "当前会话暂无内容可复制。";
                return;
            }

            try
            {
                string markdown = ChatSessionStore.ExportToMarkdown(session);
                Clipboard.SetText(markdown);
                StatusTextBlock.Text = "已复制会话 Markdown 到剪贴板";
            }
            catch (Exception ex)
            {
                OutputLogger.Error("Export", "Failed to copy Markdown to clipboard.", ex);
                StatusTextBlock.Text = "复制失败：" + ex.Message;
            }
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
            UpdateTokenEstimateUi();
            MessagesPanel.Children.Clear();
            AppendWelcomeCard();
            RefreshHistoryCountAndList();
            StatusTextBlock.Text = "已开始新会话";
        }

        private void ClearCurrentSessionMessages()
        {
            if (_isBusy)
            {
                CancelActiveRequest();
            }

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
            UpdateTokenEstimateUi();
            RefreshHistoryCountAndList();
            StatusTextBlock.Text = "已清空当前会话";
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
            UpdateTokenEstimateUi();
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

        private void UpdateTokenEstimateUi()
        {
            if (TokenEstimateTextBlock == null)
            {
                return;
            }

            int tokens = ChatSessionStore.EstimateTokens(_history);
            string formatted = tokens >= 1000
                ? string.Format("~{0:0.#}k tokens", tokens / 1000.0)
                : ("~" + tokens + " tokens");
            TokenEstimateTextBlock.Text = _history.Count > 0 ? (formatted + " · " + _history.Count + "条") : formatted;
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
                    AppendUserCard(display, msg.ContextBadge, i);
                }
                else if (string.Equals(msg.Role, "assistant", StringComparison.OrdinalIgnoreCase))
                {
                    string model = string.IsNullOrWhiteSpace(msg.ModelName) ? "AI" : msg.ModelName;
                    AssistantCardRefs card = CreateStreamingAssistantCard(model);
                    FinalizeAssistantCard(card, msg.ReasoningContent, msg.Content, i);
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
            OpenSettingsWindow(0);
        }

        private void OpenSettingsWindow(int initialTabIndex)
        {
            var window = new SettingsWindow(initialTabIndex);
            window.Owner = Window.GetWindow(this);
            window.ShowDialog();
            RefreshProfilesCombo();
            UpdateShortcutHints();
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
            _ = WarmSolutionIndexAsync(false);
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

        private void OnQuickFixErrorsClick(object sender, RoutedEventArgs e)
        {
            InsertAndFocusQuickCommand("/fix-errors ");
        }

        private void OnQuickCommitClick(object sender, RoutedEventArgs e)
        {
            InsertAndFocusQuickCommand("/commit ");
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

            // Slash command palette: active when first line starts with '/'.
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
                    PluginSettings settings = SettingsStore.Instance.Current;
                    List<PromptSuggestionItem> cmds = SlashCommandRegistry.MatchSlashCommands(beforeCaret, settings.CustomCommands);
                    ShowSuggestions(cmds, 0, beforeCaret.Length, "斜杠指令（↑↓ 选择，Tab 补全，Enter 执行，Esc 关闭）");
                    return;
                }
            }

            // @ context / directory / file mentions (supports @, @file, @file:, @file:Dir/, and @file <keyword>).
            if (TryExtractAtMentionSpan(text, caret, out int mentionStart, out int mentionLength, out string afterAt, out bool isFileBrowse))
            {
                _ = WarmSolutionIndexAsync(false);
                List<PromptSuggestionItem> mentions = SlashCommandRegistry.MatchMentions(
                    afterAt,
                    _cachedSolutionDirs,
                    _cachedSolutionFiles,
                    _isLoadingSolutionFiles);
                string header = isFileBrowse
                    ? "选择目录（Enter/Tab 进入）或文件（↑↓ 选择，Esc 关闭）"
                    : "上下文与文件引用（↑↓ 选择，Tab/Enter 插入，Esc 关闭）";
                ShowSuggestions(mentions, mentionStart, mentionLength, header);
                return;
            }

            HideSuggestPopup();
        }

        private static bool TryExtractAtMentionSpan(
            string text,
            int caret,
            out int start,
            out int length,
            out string afterAt,
            out bool isFileBrowse)
        {
            start = -1;
            length = 0;
            afterAt = string.Empty;
            isFileBrowse = false;

            int tokenStart = caret;
            while (tokenStart > 0 && !char.IsWhiteSpace(text[tokenStart - 1]))
            {
                tokenStart--;
            }

            string token = text.Substring(tokenStart, caret - tokenStart);
            if (token.StartsWith("@", StringComparison.Ordinal))
            {
                start = tokenStart;
                length = token.Length;
                afterAt = token.Substring(1);
                isFileBrowse = string.Equals(afterAt, "file", StringComparison.OrdinalIgnoreCase) ||
                               afterAt.StartsWith("file:", StringComparison.OrdinalIgnoreCase);
                return true;
            }

            // Support "@file " or "@file <keyword>" (single space after @file before caret).
            if (tokenStart > 0 && text[tokenStart - 1] == ' ')
            {
                int prevEnd = tokenStart - 1;
                int prevStart = prevEnd;
                while (prevStart > 0 && !char.IsWhiteSpace(text[prevStart - 1]))
                {
                    prevStart--;
                }
                string prevToken = text.Substring(prevStart, prevEnd - prevStart);
                if (string.Equals(prevToken, "@file", StringComparison.OrdinalIgnoreCase))
                {
                    start = prevStart;
                    length = caret - prevStart;
                    afterAt = text.Substring(prevStart + 1, length - 1);
                    isFileBrowse = true;
                    return true;
                }
            }

            return false;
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
                if (!selected.KeepPopupOpen)
                {
                    HideSuggestPopup();
                }
                PromptTextBox.Text = updated;
                PromptTextBox.CaretIndex = Math.Min(nextCaret, updated.Length);
            }
            finally
            {
                _suppressSuggestUpdate = false;
            }

            PromptTextBox.Focus();

            if (selected.KeepPopupOpen)
            {
                UpdateSuggestionsForInput();
                return;
            }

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

            ShortcutSettings shortcuts = SettingsStore.Instance.Current.Shortcuts;
            bool sendWithCtrlEnter = shortcuts != null && shortcuts.SendWithCtrlEnter;

            if (e.Key == Key.Enter)
            {
                bool shouldSend = sendWithCtrlEnter
                    ? ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
                    : ((Keyboard.Modifiers & ModifierKeys.Shift) == 0);

                if (shouldSend)
                {
                    e.Handled = true;
                    if (!_isBusy)
                    {
                        _ = SendCurrentPromptAsync();
                    }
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

            await ExecuteConversationTurnAsync(prompt, prompt, docContext, true, false, false, false, false, new List<string>());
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

            // 2. Detect @ mentions and workspace files/directories.
            bool mentionActiveFile = rawInput.IndexOf("@current", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                     rawInput.IndexOf("@file ", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                     rawInput.EndsWith("@file", StringComparison.OrdinalIgnoreCase);
            bool mentionSelection = rawInput.IndexOf("@selection", StringComparison.OrdinalIgnoreCase) >= 0;
            bool mentionWorkspace = rawInput.IndexOf("@workspace", StringComparison.OrdinalIgnoreCase) >= 0;
            bool mentionErrors = rawInput.IndexOf("@errors", StringComparison.OrdinalIgnoreCase) >= 0;
            bool mentionGit = rawInput.IndexOf("@git", StringComparison.OrdinalIgnoreCase) >= 0;
            List<string> mentionedFiles = SlashCommandRegistry.ExtractMentionedFilePaths(rawInput);

            // 3. Expand custom & built-in prompt template slash commands.
            PluginSettings settings = SettingsStore.Instance.Current;
            ActiveDocumentContext preCtx = null;
            if (rawInput.StartsWith("/", StringComparison.Ordinal))
            {
                preCtx = await EditorService.GetActiveDocumentContextAsync();
            }

            string wirePrompt = rawInput;
            bool forceIncludeCtx = mentionActiveFile || mentionSelection;
            if (SlashCommandRegistry.TryExpandPromptCommand(
                rawInput,
                settings.CustomCommands,
                preCtx,
                out string expanded,
                out bool cmdForceCtx,
                out string preferredMode,
                out bool cmdForceErrors,
                out bool cmdForceGit))
            {
                wirePrompt = expanded;
                forceIncludeCtx = forceIncludeCtx || cmdForceCtx;
                mentionErrors = mentionErrors || cmdForceErrors;
                mentionGit = mentionGit || cmdForceGit;

                if (preferredMode == "chat" || preferredMode == "agent")
                {
                    SetModeCombo(preferredMode);
                }
            }

            await ExecuteConversationTurnAsync(
                rawInput,
                wirePrompt,
                preCtx,
                forceIncludeCtx,
                mentionActiveFile,
                mentionWorkspace,
                mentionErrors,
                mentionGit,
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
                ClearCurrentSessionMessages();
                return true;
            }
            if (lower == "/history")
            {
                OnHistoryToggleClick(this, new RoutedEventArgs());
                return true;
            }
            if (lower == "/export")
            {
                OnExportSessionClick(this, new RoutedEventArgs());
                return true;
            }
            if (lower == "/copy")
            {
                OnCopySessionMdClick(this, new RoutedEventArgs());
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
                OpenSettingsWindow(0);
                return true;
            }
            if (lower == "/shortcuts" || lower.StartsWith("/shortcuts ", StringComparison.Ordinal))
            {
                if (lower.IndexOf("edit", StringComparison.Ordinal) >= 0)
                {
                    OpenSettingsWindow(2);
                }
                else
                {
                    ShortcutSettings s = SettingsStore.Instance.Current.Shortcuts ?? ShortcutSettings.CreateDefault();
                    var sb = new StringBuilder();
                    sb.AppendLine("当前快捷键配置（输入 `/shortcuts edit` 可直接打开编辑页）：");
                    sb.AppendLine("• 发送消息：" + (s.SendWithCtrlEnter ? "Ctrl+Enter（Enter 换行）" : "Enter（Shift+Enter 换行）"));
                    sb.AppendLine("• 补全接受：Tab=" + (s.EnableTabAcceptCompletion ? "开启" : "关闭") + " · Ctrl+Right 逐词=" + (s.EnableWordAcceptCompletion ? "开启" : "关闭"));
                    sb.AppendLine("• 新会话：" + SafeKeyLabel(s.NewSessionShortcut) + " · 历史：" + SafeKeyLabel(s.ToggleHistoryShortcut) + " · 导出 MD：" + SafeKeyLabel(s.ExportMarkdownShortcut));
                    sb.AppendLine("• 切换模式：" + SafeKeyLabel(s.SwitchModeShortcut) + " · 聚焦输入：" + SafeKeyLabel(s.FocusInputShortcut) + " · 清空：" + SafeKeyLabel(s.ClearSessionShortcut) + " · 设置：" + SafeKeyLabel(s.OpenSettingsShortcut));
                    sb.AppendLine("• VS 全局：Ctrl+Alt+Y 对话 | Ctrl+Shift+Alt+K 内联修改 | Ctrl+Shift+Alt+L 触发补全");
                    AppendInfoCard(sb.ToString().TrimEnd());
                }
                return true;
            }
            if (lower == "/rules")
            {
                PluginSettings settings = SettingsStore.Instance.Current;
                string root = _currentSolutionRoot;
                if (string.IsNullOrWhiteSpace(root))
                {
                    root = await EditorService.GetSolutionRootAsync();
                    _currentSolutionRoot = root ?? string.Empty;
                    _currentSolutionKey = ChatSessionStore.NormalizeSolutionKey(_currentSolutionRoot);
                }

                var sb = new StringBuilder();
                sb.AppendLine("规则与系统提示词状态：");
                sb.AppendLine("• 自动加载项目规则文件：" + (settings.AutoLoadProjectRules ? "已开启" : "已关闭"));
                ProjectRulesResult rule = settings.AutoLoadProjectRules ? ProjectRulesLoader.Load(root) : null;
                if (rule != null)
                {
                    sb.AppendLine("• 已命中项目规则文件：`" + rule.RelativePath + "`（" + rule.Content.Length + " 字符）");
                }
                else
                {
                    sb.AppendLine("• 当前解决方案根目录未检测到 `.openaistudio.md` / `AGENTS.md` / `CLAUDE.md` / `.cursorrules` / `.github/copilot-instructions.md`");
                }
                sb.AppendLine("• 全局自定义系统提示词：" + (string.IsNullOrWhiteSpace(settings.CustomSystemPrompt) ? "(未设置)" : (settings.CustomSystemPrompt.Length + " 字符")));
                sb.AppendLine("• 历史上下文上限：" + (settings.MaxHistoryMessages == 0 ? "不限制" : (settings.MaxHistoryMessages + " 条")));
                sb.AppendLine("• Agent 单次最大步数：" + (settings.MaxAgentIterations == 0 ? "不限制" : (settings.MaxAgentIterations + " 步")));
                AppendInfoCard(sb.ToString().TrimEnd());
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
                PluginSettings settings = SettingsStore.Instance.Current;
                AppendInfoCard(SlashCommandRegistry.BuildHelpMarkdown(settings.CustomCommands, settings.Shortcuts));
                return true;
            }

            return false;
        }

        private static string SafeKeyLabel(string gesture)
        {
            return string.IsNullOrWhiteSpace(gesture) ? "未绑定" : gesture;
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
            bool includeErrors,
            bool includeGit,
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

            string solutionRoot = await EnsureSolutionRootAsync();
            string extraContext = await BuildExtraMentionContextAsync(solutionRoot, includeWorkspace, includeErrors, includeGit, mentionedFiles);
            string wireContent = BuildUserMessageWithContext(promptText, ctx, includeFile, includeSelection, extraContext);
            string badge = BuildContextBadge(ctx, includeFile, includeSelection, includeWorkspace, includeErrors, includeGit, mentionedFiles);

            int userIdx = _history.Count;
            AppendUserCard(displayText, badge, userIdx);

            _history.Add(new ChatMessage
            {
                Role = "user",
                Content = wireContent,
                DisplayText = displayText,
                ContextBadge = badge
            });
            PersistCurrentSession();

            await RunModelLoopAsync(profile, settings, solutionRoot);
        }

        private async Task RegenerateFromAssistantIndexAsync(int assistantHistoryIndex)
        {
            if (_isBusy)
            {
                return;
            }

            PluginSettings settings = SettingsStore.Instance.Current;
            ModelProfile profile = settings.GetActiveProfile();
            if (profile == null)
            {
                AppendErrorCard("未找到可用的模型配置，请先点击“设置”添加模型或第三方网关。");
                return;
            }

            int startScan = Math.Min(assistantHistoryIndex - 1, _history.Count - 1);
            int userIdx = -1;
            for (int i = startScan; i >= 0; i--)
            {
                if (_history[i] != null && string.Equals(_history[i].Role, "user", StringComparison.OrdinalIgnoreCase))
                {
                    userIdx = i;
                    break;
                }
            }

            if (userIdx < 0)
            {
                StatusTextBlock.Text = "未找到对应的用户提问，无法重新生成。";
                return;
            }

            if (_history.Count > userIdx + 1)
            {
                _history.RemoveRange(userIdx + 1, _history.Count - (userIdx + 1));
            }

            PersistCurrentSession();
            RenderSessionToUi(_currentSession);

            string solutionRoot = await EnsureSolutionRootAsync();
            await RunModelLoopAsync(profile, settings, solutionRoot);
        }

        private async Task<string> EnsureSolutionRootAsync()
        {
            if (string.IsNullOrWhiteSpace(_currentSolutionRoot))
            {
                string root = await EditorService.GetSolutionRootAsync();
                _currentSolutionRoot = root ?? string.Empty;
                _currentSolutionKey = ChatSessionStore.NormalizeSolutionKey(_currentSolutionRoot);
            }
            return _currentSolutionRoot;
        }

        private async Task RunModelLoopAsync(ModelProfile profile, PluginSettings settings, string solutionRoot)
        {
            CancelActiveRequest();
            SetBusy(true);
            var cts = new CancellationTokenSource();
            _activeCts = cts;
            CancellationToken ct = cts.Token;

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

                int maxIterations = agentMode ? Math.Max(0, settings.MaxAgentIterations) : 1;
                for (int step = 0; maxIterations == 0 || step < maxIterations; step++)
                {
                    ct.ThrowIfCancellationRequested();
                    StatusTextBlock.Text = agentMode && step > 0
                        ? ("Agent 正在执行第 " + (step + 1) + " 轮推理...")
                        : ("正在请求 " + profile.ChatModel + "...");

                    List<ChatMessage> requestMessages = BuildRequestMessages(agentMode, solutionRoot, settings);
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

                    int assistantIdx = _history.Count;
                    _history.Add(new ChatMessage
                    {
                        Role = "assistant",
                        Content = turn.Content,
                        ReasoningContent = turn.Reasoning,
                        ToolCalls = turn.ToolCalls,
                        ModelName = profile.ChatModel
                    });

                    FinalizeAssistantCard(card, turn.Reasoning, turn.Content, assistantIdx);
                    UpdateTokenEstimateUi();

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

                    if (maxIterations > 0 && step == maxIterations - 1)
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
                        "Agent 已达到单次最大工具调用步数上限（" + maxIterations + " 步），任务可能尚未收尾。可在“设置 → 规则与高级”调整上限（填 0 不限制）。",
                        "继续执行",
                        false,
                        true);
                    StatusTextBlock.Text = "达到 Agent 最大步数上限 (" + maxIterations + ")";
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
                if (ReferenceEquals(_activeCts, cts))
                {
                    _activeCts = null;
                }
                cts.Dispose();
            }
        }

        private async Task<string> BuildExtraMentionContextAsync(
            string solutionRoot,
            bool includeWorkspace,
            bool includeErrors,
            bool includeGit,
            List<string> mentionedFiles)
        {
            var sb = new StringBuilder();

            if (includeErrors)
            {
                List<VsErrorItemInfo> errors = await EditorService.GetErrorListItemsAsync(50, true);
                if (errors.Count > 0)
                {
                    sb.Append(EditorService.FormatErrorItems(errors));
                }
                else
                {
                    sb.AppendLine("Visual Studio 错误列表：当前无编译错误或警告。");
                    sb.AppendLine();
                }
            }

            if (includeGit && !string.IsNullOrWhiteSpace(solutionRoot))
            {
                string gitSummary = await GitService.BuildGitContextSummaryAsync(solutionRoot, 14000);
                if (!string.IsNullOrEmpty(gitSummary))
                {
                    sb.Append(gitSummary);
                }
            }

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
                        fullPath = Path.GetFullPath(Path.Combine(solutionRoot, rel));
                    }
                    catch
                    {
                        continue;
                    }

                    if (Directory.Exists(fullPath) || rel.EndsWith("/", StringComparison.Ordinal) || rel.EndsWith("\\", StringComparison.Ordinal))
                    {
                        string dirContext = WorkspaceToolExecutor.TryBuildDirectoryContext(solutionRoot, rel, 100, 6, 18000);
                        if (!string.IsNullOrEmpty(dirContext))
                        {
                            sb.Append(dirContext);
                        }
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

        private List<ChatMessage> BuildRequestMessages(bool agentMode, string solutionRoot, PluginSettings settings)
        {
            var sysSb = new StringBuilder();
            if (agentMode)
            {
                sysSb.Append("你是嵌入在 Visual Studio 2026 中的专业 AI 编程智能体。当前工作区根目录: ")
                     .Append(solutionRoot)
                     .Append("。\n请使用简体中文回答。修改文件前请先用 read_file 核对精确内容，再用 edit_file 或 write_file 发起修改。" +
                             "你也可以使用 get_errors 查看编译错误列表、git_status/git_diff 查看仓库变更、open_file 在编辑器中打开并定位文件。" +
                             "如需新建/修改多个文件，可分步调用工具。给出代码时保持清晰、可直接编译。");
            }
            else
            {
                sysSb.Append("你是嵌入在 Visual Studio 2026 中的专业 AI 编程助手。请使用简体中文简洁准确地回答问题。" +
                             "提供代码片段时请使用带语言标记的 Markdown 代码块（例如 ```csharp）。");
            }

            if (settings != null && settings.AutoLoadProjectRules)
            {
                ProjectRulesResult rules = ProjectRulesLoader.Load(solutionRoot);
                if (rules != null && !string.IsNullOrWhiteSpace(rules.Content))
                {
                    sysSb.Append("\n\n【项目规则（来源：").Append(rules.RelativePath).Append("）】\n");
                    sysSb.Append(rules.Content);
                }
            }

            if (settings != null && !string.IsNullOrWhiteSpace(settings.CustomSystemPrompt))
            {
                sysSb.Append("\n\n【用户全局系统指令】\n");
                sysSb.Append(settings.CustomSystemPrompt.Trim());
            }

            var list = new List<ChatMessage>
            {
                new ChatMessage { Role = "system", Content = sysSb.ToString() }
            };

            int startIdx = 0;
            if (settings != null && settings.MaxHistoryMessages > 0 && _history.Count > settings.MaxHistoryMessages)
            {
                startIdx = _history.Count - settings.MaxHistoryMessages;
                // Align to a user message boundary so tool messages are never orphaned from assistant tool_calls.
                int aligned = -1;
                for (int i = startIdx; i < _history.Count; i++)
                {
                    if (_history[i] != null && string.Equals(_history[i].Role, "user", StringComparison.OrdinalIgnoreCase))
                    {
                        aligned = i;
                        break;
                    }
                }
                if (aligned >= 0)
                {
                    startIdx = aligned;
                }
            }

            for (int i = startIdx; i < _history.Count; i++)
            {
                list.Add(_history[i]);
            }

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
            bool includeErrors,
            bool includeGit,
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
            if (includeErrors)
            {
                parts.Add("@errors");
            }
            if (includeGit)
            {
                parts.Add("@git");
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
            CancellationTokenSource cts = _activeCts;
            if (cts != null && !cts.IsCancellationRequested)
            {
                try { cts.Cancel(); } catch { }
            }
        }

        // ---------------------- UI Card Builders ----------------------

        private static SolidColorBrush FrozenBrush(byte a, byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            brush.Freeze();
            return brush;
        }

        private static SolidColorBrush FrozenBrush(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        private Style TryFindStyle(string key)
        {
            return TryFindResource(key) as Style;
        }

        private void ForwardMouseWheelToChatScroll(object sender, MouseWheelEventArgs e)
        {
            if (e.Handled || ChatScrollViewer == null)
            {
                return;
            }

            e.Handled = true;
            var eventArg = new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
            {
                RoutedEvent = UIElement.MouseWheelEvent,
                Source = sender
            };
            ChatScrollViewer.RaiseEvent(eventArg);
        }

        private Border CreateTagPill(string label, Color rgb)
        {
            return new Border
            {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 1.5, 6, 1.5),
                Margin = new Thickness(0, 0, 4, 3),
                Background = FrozenBrush(34, rgb.R, rgb.G, rgb.B),
                BorderBrush = FrozenBrush(80, rgb.R, rgb.G, rgb.B),
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = label,
                    FontSize = 10,
                    Foreground = FrozenBrush(rgb)
                }
            };
        }

        private void AppendWelcomeCard()
        {
            var stack = new StackPanel();

            var topRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            topRow.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(7, 2, 7, 2),
                Margin = new Thickness(0, 0, 8, 0),
                Background = FrozenBrush(255, 14, 165, 233),
                Child = new TextBlock
                {
                    Text = "AI",
                    FontSize = 10.5,
                    FontWeight = FontWeights.Bold,
                    Foreground = Brushes.White
                }
            });
            topRow.Children.Add(new TextBlock
            {
                Text = "OpenAI Studio  v" + PackageGuids.ProductVersion,
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            });
            stack.Children.Add(topRow);

            stack.Children.Add(new TextBlock
            {
                Text = "接入任意 OpenAI 兼容网关、DeepSeek 或本地 Ollama。支持流式对话、Agent 工具修改、代码 Diff 审批与多行 FIM 补全。",
                TextWrapping = TextWrapping.Wrap,
                Opacity = 0.78,
                FontSize = 12,
                LineHeight = 19,
                Margin = new Thickness(0, 0, 0, 10)
            });

            var starters = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            starters.Children.Add(MakeStarterChip("解释当前代码", "/explain "));
            starters.Children.Add(MakeStarterChip("修复 VS 编译报错", "/fix-errors "));
            starters.Children.Add(MakeStarterChip("生成 Git Commit", "/commit "));
            starters.Children.Add(MakeStarterChip("代码审查 Review", "/review "));
            stack.Children.Add(starters);

            stack.Children.Add(new TextBlock
            {
                Text = "Ctrl+Alt+Y 对话 · Ctrl+Shift+Alt+K 内联修改 · Ctrl+Shift+Alt+L 补全 · Tab 接受灰字",
                TextWrapping = TextWrapping.Wrap,
                Opacity = 0.56,
                FontSize = 10.5
            });

            var border = new Border
            {
                Padding = new Thickness(14, 12, 14, 12),
                Margin = new Thickness(0, 2, 0, 10),
                CornerRadius = new CornerRadius(10),
                Background = FrozenBrush(20, 14, 165, 233),
                BorderBrush = FrozenBrush(62, 14, 165, 233),
                BorderThickness = new Thickness(1),
                Child = stack
            };
            MessagesPanel.Children.Add(border);
        }

        private Button MakeStarterChip(string label, string command)
        {
            var btn = new Button
            {
                Content = label,
                Style = TryFindStyle("ChipButton"),
                Margin = new Thickness(0, 0, 5, 5),
                Padding = new Thickness(9, 4, 9, 4)
            };
            btn.Click += delegate { InsertAndFocusQuickCommand(command); };
            return btn;
        }

        private void AppendUserCard(string text, string contextBadge, int historyIndex)
        {
            var stack = new StackPanel();
            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            DockPanel.SetDock(actions, Dock.Right);

            var copyBtn = MakeSmallButton("复制", "GhostButton");
            copyBtn.Click += delegate
            {
                Clipboard.SetText(text ?? string.Empty);
                StatusTextBlock.Text = "已复制提问内容";
            };
            actions.Children.Add(copyBtn);

            if (historyIndex >= 0)
            {
                var editResendBtn = MakeSmallButton("编辑重发", "GhostButton");
                editResendBtn.Click += delegate
                {
                    if (_isBusy)
                    {
                        StatusTextBlock.Text = "请先停止当前生成后再编辑重发。";
                        return;
                    }
                    if (historyIndex >= 0 && historyIndex < _history.Count)
                    {
                        _history.RemoveRange(historyIndex, _history.Count - historyIndex);
                        PersistCurrentSession();
                        RenderSessionToUi(_currentSession);
                    }
                    _suppressSuggestUpdate = true;
                    try
                    {
                        HideSuggestPopup();
                        PromptTextBox.Text = text ?? string.Empty;
                        PromptTextBox.CaretIndex = (PromptTextBox.Text ?? string.Empty).Length;
                    }
                    finally
                    {
                        _suppressSuggestUpdate = false;
                    }
                    PromptTextBox.Focus();
                    StatusTextBlock.Text = "已将消息放回输入框，修改后发送即可。";
                };
                actions.Children.Add(editResendBtn);
            }

            header.Children.Add(actions);
            header.Children.Add(new TextBlock
            {
                Text = "你",
                FontWeight = FontWeights.SemiBold,
                FontSize = 11,
                Opacity = 0.72,
                VerticalAlignment = VerticalAlignment.Center
            });
            stack.Children.Add(header);

            if (!string.IsNullOrEmpty(contextBadge))
            {
                var badgeWrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
                string[] parts = contextBadge.Split(new[] { " · " }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < parts.Length; i++)
                {
                    badgeWrap.Children.Add(CreateTagPill(parts[i], Color.FromRgb(14, 165, 233)));
                }
                stack.Children.Add(badgeWrap);
            }

            var msgBox = new TextBox
            {
                Text = text,
                IsReadOnly = true,
                Style = TryFindStyle("BorderlessTextBox"),
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap
            };
            msgBox.PreviewMouseWheel += ForwardMouseWheelToChatScroll;
            stack.Children.Add(msgBox);

            var card = new Border
            {
                Padding = new Thickness(11, 9, 11, 9),
                Margin = new Thickness(26, 0, 0, 10),
                CornerRadius = new CornerRadius(10, 10, 3, 10),
                Background = FrozenBrush(26, 14, 165, 233),
                BorderBrush = FrozenBrush(72, 14, 165, 233),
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
            public StackPanel FooterPanel;
            public TextBox StreamingTextBox;
        }

        private AssistantCardRefs CreateStreamingAssistantCard(string modelName)
        {
            var rootStack = new StackPanel();

            var hdr = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            hdr.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 1, 5, 1),
                Margin = new Thickness(0, 0, 6, 0),
                Background = FrozenBrush(255, 14, 165, 233),
                Child = new TextBlock
                {
                    Text = "AI",
                    FontSize = 9.5,
                    FontWeight = FontWeights.Bold,
                    Foreground = Brushes.White
                }
            });
            hdr.Children.Add(new TextBlock
            {
                Text = modelName,
                FontWeight = FontWeights.SemiBold,
                FontSize = 11,
                Opacity = 0.72,
                VerticalAlignment = VerticalAlignment.Center
            });
            rootStack.Children.Add(hdr);

            var reasoningBox = new TextBox
            {
                IsReadOnly = true,
                Style = TryFindStyle("BorderlessTextBox"),
                Opacity = 0.78,
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap
            };
            reasoningBox.PreviewMouseWheel += ForwardMouseWheelToChatScroll;
            var reasoningExpander = new Expander
            {
                Header = "思考过程",
                IsExpanded = false,
                Visibility = Visibility.Collapsed,
                Margin = new Thickness(0, 0, 0, 7),
                FontSize = 11,
                Content = new Border
                {
                    Padding = new Thickness(9, 6, 8, 6),
                    Background = FrozenBrush(16, 128, 128, 128),
                    BorderBrush = FrozenBrush(110, 14, 165, 233),
                    BorderThickness = new Thickness(2.5, 0, 0, 0),
                    CornerRadius = new CornerRadius(0, 5, 5, 0),
                    Child = reasoningBox
                }
            };
            rootStack.Children.Add(reasoningExpander);

            var bodyPanel = new StackPanel();
            var streamingBox = new TextBox
            {
                Text = "正在生成...",
                IsReadOnly = true,
                Style = TryFindStyle("BorderlessTextBox"),
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap
            };
            streamingBox.PreviewMouseWheel += ForwardMouseWheelToChatScroll;
            bodyPanel.Children.Add(streamingBox);
            rootStack.Children.Add(bodyPanel);

            var footerPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 6, 0, 0),
                Visibility = Visibility.Collapsed
            };
            rootStack.Children.Add(footerPanel);

            var card = new Border
            {
                Padding = new Thickness(11, 9, 11, 9),
                Margin = new Thickness(0, 0, 4, 10),
                CornerRadius = new CornerRadius(10),
                Background = FrozenBrush(14, 128, 128, 128),
                BorderBrush = FrozenBrush(36, 128, 128, 128),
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
                FooterPanel = footerPanel,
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

        private void FinalizeAssistantCard(AssistantCardRefs card, string reasoning, string content, int historyIndex)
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
                    Opacity = 0.65,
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
                        var md = MarkdownBlockRenderer.CreateMarkdownBlock(seg.Content, Foreground, ForwardMouseWheelToChatScroll);
                        md.Margin = new Thickness(0, 0, 0, 4);
                        card.BodyPanel.Children.Add(md);
                    }
                    else
                    {
                        card.BodyPanel.Children.Add(BuildCodeBlockCard(seg.Language, seg.Content));
                    }
                }
            }

            card.FooterPanel.Children.Clear();
            var copyAllBtn = MakeSmallButton("复制全文", "GhostButton");
            copyAllBtn.Click += delegate
            {
                Clipboard.SetText(content ?? string.Empty);
                StatusTextBlock.Text = "已复制 AI 回复全文";
            };
            card.FooterPanel.Children.Add(copyAllBtn);

            if (historyIndex >= 0)
            {
                var regenBtn = MakeSmallButton("重新生成", "GhostButton");
                regenBtn.Click += delegate
                {
                    if (!_isBusy)
                    {
                        _ = RegenerateFromAssistantIndexAsync(historyIndex);
                    }
                };
                card.FooterPanel.Children.Add(regenBtn);
            }
            card.FooterPanel.Visibility = Visibility.Visible;

            ScrollToBottom();
        }

        private UIElement BuildCodeBlockCard(string language, string code)
        {
            var outer = new StackPanel();

            var header = new DockPanel { Margin = new Thickness(0) };
            header.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(language) ? "code" : language.ToLowerInvariant(),
                FontFamily = new FontFamily("Consolas, Cascadia Mono, Courier New"),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Opacity = 0.78,
                VerticalAlignment = VerticalAlignment.Center
            });

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            DockPanel.SetDock(buttons, Dock.Right);

            var copyBtn = MakeSmallButton("复制", "GhostButton");
            copyBtn.ToolTip = "复制此代码块";
            copyBtn.Click += delegate { Clipboard.SetText(code ?? string.Empty); StatusTextBlock.Text = "已复制代码"; };

            var insertBtn = MakeSmallButton("插入", "GhostButton");
            insertBtn.ToolTip = "插入到当前编辑器光标位置";
            insertBtn.Click += delegate { _ = EditorService.InsertAtCaretAsync(code); StatusTextBlock.Text = "已插入光标位置"; };

            var replaceBtn = MakeSmallButton("替换", "GhostButton");
            replaceBtn.ToolTip = "替换编辑器中选中的代码";
            replaceBtn.Click += delegate { _ = EditorService.ReplaceSelectionAsync(code); StatusTextBlock.Text = "已替换选中代码"; };

            var diffBtn = MakeSmallButton("Diff", "GhostButton");
            diffBtn.ToolTip = "在 Visual Studio Diff 窗口对比差异";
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

            outer.Children.Add(new Border
            {
                Padding = new Thickness(9, 4, 6, 4),
                CornerRadius = new CornerRadius(7, 7, 0, 0),
                Background = FrozenBrush(24, 128, 128, 128),
                BorderBrush = FrozenBrush(36, 128, 128, 128),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Child = header
            });

            var codeBox = new TextBox
            {
                Text = code,
                IsReadOnly = true,
                Style = TryFindStyle("BorderlessTextBox"),
                FontFamily = new FontFamily("Consolas, Cascadia Mono, Courier New"),
                FontSize = 11.8,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(9, 7, 9, 8)
            };
            codeBox.PreviewMouseWheel += ForwardMouseWheelToChatScroll;
            outer.Children.Add(codeBox);

            return new Border
            {
                Margin = new Thickness(0, 4, 0, 8),
                CornerRadius = new CornerRadius(8),
                Background = FrozenBrush(36, 0, 0, 0),
                BorderBrush = FrozenBrush(46, 128, 128, 128),
                BorderThickness = new Thickness(1),
                Child = outer
            };
        }

        private void AppendToolCallBadge(ToolCallInfo call, string resultJson)
        {
            string argsText = call.Arguments ?? string.Empty;
            string shortSummary = call.Name + (argsText.Length == 0 ? string.Empty : ("  " + (argsText.Length > 90 ? argsText.Substring(0, 90) + "..." : argsText)));
            string shortResult = resultJson != null && resultJson.Length > 1200 ? resultJson.Substring(0, 1200) + "..." : resultJson;

            var resBox = new TextBox
            {
                Text = shortResult,
                IsReadOnly = true,
                Style = TryFindStyle("BorderlessTextBox"),
                FontFamily = new FontFamily("Consolas, Courier New"),
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                Opacity = 0.85,
                Padding = new Thickness(4, 2, 4, 2)
            };
            resBox.PreviewMouseWheel += ForwardMouseWheelToChatScroll;

            var expander = new Expander
            {
                Header = "工具  " + shortSummary,
                FontSize = 11,
                IsExpanded = false,
                Content = resBox
            };

            MessagesPanel.Children.Add(new Border
            {
                Margin = new Thickness(0, 0, 4, 7),
                Padding = new Thickness(8, 5, 8, 5),
                CornerRadius = new CornerRadius(7),
                Background = FrozenBrush(20, 16, 185, 129),
                BorderBrush = FrozenBrush(80, 16, 185, 129),
                BorderThickness = new Thickness(3, 1, 1, 1),
                Child = expander
            });
            ScrollToBottom();
        }

        private void AppendPendingEditCard(PendingFileEdit edit)
        {
            Color accentRgb = edit.IsApplied ? Color.FromRgb(16, 185, 129) : Color.FromRgb(245, 158, 11);
            var statusLabel = new TextBlock
            {
                Text = edit.IsApplied ? "已自动应用修改" : (edit.IsNewFile ? "待确认：新建文件" : "待确认：修改文件"),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = FrozenBrush(accentRgb)
            };

            var stack = new StackPanel();
            stack.Children.Add(statusLabel);
            stack.Children.Add(new TextBlock
            {
                Text = edit.RelativePath + (string.IsNullOrWhiteSpace(edit.Explanation) ? string.Empty : (" — " + edit.Explanation)),
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12,
                Margin = new Thickness(0, 3, 0, 8)
            });

            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            var diffBtn = MakeSmallButton("查看 VS Diff", null);
            diffBtn.Padding = new Thickness(9, 3, 9, 3);
            diffBtn.Click += delegate
            {
                _ = EditorService.OpenDiffPreviewAsync("Agent Diff: " + edit.RelativePath, edit.RelativePath, edit.OriginalContent, edit.ProposedContent);
            };
            actions.Children.Add(diffBtn);

            if (!edit.IsApplied)
            {
                var applyBtn = MakeSmallButton("应用修改", "PrimaryButton");
                applyBtn.Padding = new Thickness(10, 3, 10, 3);
                var ignoreBtn = MakeSmallButton("忽略", "GhostButton");
                ignoreBtn.Padding = new Thickness(8, 3, 8, 3);

                applyBtn.Click += delegate
                {
                    _ = ThreadHelper.JoinableTaskFactory.RunAsync(async delegate
                    {
                        bool ok = await EditorService.ApplyFileEditAsync(edit);
                        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                        statusLabel.Text = ok ? "已应用修改（打开的文档支持 Ctrl+Z 撤销）" : "应用失败，请查看输出日志";
                        statusLabel.Foreground = FrozenBrush(ok ? Color.FromRgb(16, 185, 129) : Color.FromRgb(239, 68, 68));
                        applyBtn.IsEnabled = !ok;
                        ignoreBtn.IsEnabled = !ok;
                    });
                };

                ignoreBtn.Click += delegate
                {
                    edit.IsDismissed = true;
                    statusLabel.Text = "已忽略";
                    statusLabel.Foreground = FrozenBrush(Colors.Gray);
                    applyBtn.IsEnabled = false;
                    ignoreBtn.IsEnabled = false;
                };

                actions.Children.Add(applyBtn);
                actions.Children.Add(ignoreBtn);
            }

            stack.Children.Add(actions);

            MessagesPanel.Children.Add(new Border
            {
                Margin = new Thickness(0, 0, 4, 10),
                Padding = new Thickness(10, 8, 10, 8),
                CornerRadius = new CornerRadius(8),
                Background = FrozenBrush(20, accentRgb.R, accentRgb.G, accentRgb.B),
                BorderBrush = FrozenBrush(95, accentRgb.R, accentRgb.G, accentRgb.B),
                BorderThickness = new Thickness(3, 1, 1, 1),
                Child = stack
            });
            ScrollToBottom();
        }

        private void AppendInfoCard(string message)
        {
            var infoBox = new TextBox
            {
                Text = message,
                IsReadOnly = true,
                Style = TryFindStyle("BorderlessTextBox"),
                Opacity = 0.84,
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap
            };
            infoBox.PreviewMouseWheel += ForwardMouseWheelToChatScroll;

            MessagesPanel.Children.Add(new Border
            {
                Margin = new Thickness(0, 0, 4, 8),
                Padding = new Thickness(10, 7, 10, 7),
                CornerRadius = new CornerRadius(8),
                Background = FrozenBrush(16, 14, 165, 233),
                BorderBrush = FrozenBrush(80, 14, 165, 233),
                BorderThickness = new Thickness(3, 1, 1, 1),
                Child = infoBox
            });
            ScrollToBottom();
        }

        private void AppendContinueWarningCard(string message, string continueButtonText, bool showSetUnlimitedButton, bool showUnlimitedStepsButton = false)
        {
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = message,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12,
                Margin = new Thickness(0, 0, 0, 8)
            });

            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            var continueBtn = MakeSmallButton(continueButtonText, "PrimaryButton");
            continueBtn.Padding = new Thickness(10, 3, 10, 3);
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
                        false,
                        false,
                        new List<string>());
                }
            };
            actions.Children.Add(continueBtn);

            if (showUnlimitedStepsButton)
            {
                var unlimitedStepsBtn = MakeSmallButton("设为不限制 (0) 并继续", null);
                unlimitedStepsBtn.Padding = new Thickness(9, 3, 9, 3);
                unlimitedStepsBtn.Click += delegate
                {
                    if (_isBusy)
                    {
                        return;
                    }
                    PluginSettings current = SettingsStore.Instance.Current;
                    current.MaxAgentIterations = 0;
                    SettingsStore.Instance.Save(current);
                    _ = ExecuteConversationTurnAsync(
                        "设为不限制 (0) 并继续",
                        "请从刚才中断的地方继续完成，不要重复已经输出的内容。",
                        null,
                        false,
                        false,
                        false,
                        false,
                        false,
                        new List<string>());
                };
                actions.Children.Add(unlimitedStepsBtn);
            }

            if (showSetUnlimitedButton)
            {
                var unlimitedBtn = MakeSmallButton("设为不限制 (0) 并继续", null);
                unlimitedBtn.Padding = new Thickness(9, 3, 9, 3);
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
                        false,
                        false,
                        new List<string>());
                };
                actions.Children.Add(unlimitedBtn);
            }

            stack.Children.Add(actions);

            MessagesPanel.Children.Add(new Border
            {
                Margin = new Thickness(0, 0, 4, 10),
                Padding = new Thickness(10, 8, 10, 8),
                CornerRadius = new CornerRadius(8),
                Background = FrozenBrush(24, 245, 158, 11),
                BorderBrush = FrozenBrush(100, 245, 158, 11),
                BorderThickness = new Thickness(3, 1, 1, 1),
                Child = stack
            });
            ScrollToBottom();
        }

        private void AppendErrorCard(string message)
        {
            var errBox = new TextBox
            {
                Text = message,
                IsReadOnly = true,
                Style = TryFindStyle("BorderlessTextBox"),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap
            };
            errBox.PreviewMouseWheel += ForwardMouseWheelToChatScroll;

            MessagesPanel.Children.Add(new Border
            {
                Margin = new Thickness(0, 0, 4, 10),
                Padding = new Thickness(10, 8, 10, 8),
                CornerRadius = new CornerRadius(8),
                Background = FrozenBrush(24, 239, 68, 68),
                BorderBrush = FrozenBrush(105, 239, 68, 68),
                BorderThickness = new Thickness(3, 1, 1, 1),
                Child = errBox
            });
            ScrollToBottom();
        }

        private Button MakeSmallButton(string text, string styleKey)
        {
            var btn = new Button
            {
                Content = text,
                Padding = new Thickness(6, 2, 6, 2),
                Margin = new Thickness(0, 0, 3, 0),
                FontSize = 10.5
            };
            if (!string.IsNullOrEmpty(styleKey))
            {
                Style st = TryFindStyle(styleKey);
                if (st != null)
                {
                    btn.Style = st;
                }
            }
            return btn;
        }

        private void ScrollToBottom()
        {
            ChatScrollViewer.ScrollToEnd();
        }
    }
}
