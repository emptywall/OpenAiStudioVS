using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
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
    public partial class SettingsWindow : Window
    {
        private readonly PluginSettings _working;
        private readonly LlmClient _client = new LlmClient();

        private ModelProfile _selectedProfile;
        private bool _suppressSelectionSave;

        private CustomSlashCommand _selectedCommand;
        private bool _suppressCommandSelectionSave;
        private CancellationTokenSource _fetchCts;

        public SettingsWindow() : this(0)
        {
        }

        public SettingsWindow(int initialTabIndex)
        {
            InitializeComponent();
            _working = SettingsStore.Instance.Current;
            if (_working.Shortcuts == null)
            {
                _working.Shortcuts = ShortcutSettings.CreateDefault();
            }
            if (_working.CustomCommands == null)
            {
                _working.CustomCommands = new List<CustomSlashCommand>();
            }

            // Tab 1: Profiles
            RebuildList(_working.ActiveProfileId);

            // Tab 2: Custom Slash Commands
            RebuildCustomCommandsList(0);

            // Tab 3: Shortcuts
            PopulateShortcuts(_working.Shortcuts);

            // Tab 4: Rules & Advanced
            EnableAutoCompletionCheckBox.IsChecked = _working.EnableAutoCompletion;
            DebounceTextBox.Text = _working.CompletionDebounceMs.ToString(CultureInfo.InvariantCulture);
            MaxLinesTextBox.Text = _working.MaxCompletionLines.ToString(CultureInfo.InvariantCulture);
            MaxHistoryMessagesTextBox.Text = _working.MaxHistoryMessages.ToString(CultureInfo.InvariantCulture);
            MaxAgentIterationsTextBox.Text = _working.MaxAgentIterations.ToString(CultureInfo.InvariantCulture);
            EnableAutoApplyCheckBox.IsChecked = _working.EnableAgentAutoApply;
            EnableFileLogCheckBox.IsChecked = _working.EnableFileLog;
            AutoLoadProjectRulesCheckBox.IsChecked = _working.AutoLoadProjectRules;
            CustomSystemPromptTextBox.Text = _working.CustomSystemPrompt ?? string.Empty;

            if (initialTabIndex >= 0 && initialTabIndex < MainTabControl.Items.Count)
            {
                MainTabControl.SelectedIndex = initialTabIndex;
            }

            Closed += delegate { CancelFetch(); };
        }

        private void CancelFetch()
        {
            CancellationTokenSource cts = _fetchCts;
            if (cts != null && !cts.IsCancellationRequested)
            {
                try { cts.Cancel(); } catch { }
            }
        }

        // ---------------------- Tab 1: Model Profiles ----------------------

        private void RebuildList(string selectId)
        {
            _suppressSelectionSave = true;
            try
            {
                ProfilesListBox.Items.Clear();
                int selectIdx = 0;
                for (int i = 0; i < _working.Profiles.Count; i++)
                {
                    ModelProfile p = _working.Profiles[i];
                    ProfilesListBox.Items.Add(p);
                    if (string.Equals(p.Id, selectId, StringComparison.OrdinalIgnoreCase))
                    {
                        selectIdx = i;
                    }
                }

                if (ProfilesListBox.Items.Count > 0)
                {
                    ProfilesListBox.SelectedIndex = selectIdx;
                    _selectedProfile = ProfilesListBox.SelectedItem as ModelProfile;
                    PopulateEditor(_selectedProfile);
                }
                else
                {
                    _selectedProfile = null;
                }
            }
            finally
            {
                _suppressSelectionSave = false;
            }
        }

        private void OnProfileListSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressSelectionSave)
            {
                return;
            }

            if (_selectedProfile != null)
            {
                SaveEditorIntoProfile(_selectedProfile);
                ProfilesListBox.Items.Refresh();
            }

            _selectedProfile = ProfilesListBox.SelectedItem as ModelProfile;
            if (_selectedProfile != null)
            {
                PopulateEditor(_selectedProfile);
            }
        }

        private void PopulateEditor(ModelProfile p)
        {
            if (p == null)
            {
                return;
            }

            ProfileNameTextBox.Text = p.Name ?? string.Empty;
            BaseUrlTextBox.Text = p.BaseUrl ?? string.Empty;
            SetCurrentApiKey(p.ApiKey ?? string.Empty);
            ChatModelComboBox.Text = p.ChatModel ?? string.Empty;
            TemperatureTextBox.Text = p.Temperature.ToString("0.##", CultureInfo.InvariantCulture);
            MaxChatTokensTextBox.Text = p.MaxChatTokens.ToString(CultureInfo.InvariantCulture);
            ExtraHeadersTextBox.Text = p.ExtraHeadersJson ?? string.Empty;

            CompletionModeComboBox.SelectedIndex = (int)p.CompletionMode;
            CompletionBaseUrlTextBox.Text = p.CompletionBaseUrl ?? string.Empty;
            SetCurrentCompletionApiKey(p.CompletionApiKey ?? string.Empty);
            CompletionModelComboBox.Text = p.CompletionModel ?? string.Empty;
            MaxCompletionTokensTextBox.Text = p.MaxCompletionTokens.ToString(CultureInfo.InvariantCulture);
        }

        private void SaveEditorIntoProfile(ModelProfile p)
        {
            if (p == null)
            {
                return;
            }

            p.Name = (ProfileNameTextBox.Text ?? string.Empty).Trim();
            p.BaseUrl = (BaseUrlTextBox.Text ?? string.Empty).Trim();
            p.ApiKey = GetCurrentApiKey();
            p.ChatModel = (ChatModelComboBox.Text ?? string.Empty).Trim();
            p.ExtraHeadersJson = (ExtraHeadersTextBox.Text ?? string.Empty).Trim();

            if (double.TryParse(TemperatureTextBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double temp))
            {
                p.Temperature = Math.Max(0.0, Math.Min(2.0, temp));
            }
            if (int.TryParse(MaxChatTokensTextBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int maxChat) && maxChat >= 0)
            {
                p.MaxChatTokens = maxChat;
            }

            int modeIndex = CompletionModeComboBox.SelectedIndex;
            p.CompletionMode = (modeIndex >= 0 && modeIndex <= 2)
                ? (CompletionApiMode)modeIndex
                : CompletionApiMode.OpenAiChatFim;

            p.CompletionBaseUrl = (CompletionBaseUrlTextBox.Text ?? string.Empty).Trim();
            p.CompletionApiKey = GetCurrentCompletionApiKey();
            p.CompletionModel = (CompletionModelComboBox.Text ?? string.Empty).Trim();
            if (int.TryParse(MaxCompletionTokensTextBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int maxComp) && maxComp > 0)
            {
                p.MaxCompletionTokens = maxComp;
            }
        }

        private void OnAddProfileClick(object sender, RoutedEventArgs e)
        {
            if (_selectedProfile != null)
            {
                SaveEditorIntoProfile(_selectedProfile);
            }

            var newProfile = new ModelProfile
            {
                Name = "自定义 OpenAI 兼容网关",
                BaseUrl = "https://api.openai.com/v1",
                ChatModel = "gpt-4.1",
                CompletionModel = "gpt-4.1-mini",
                CompletionMode = CompletionApiMode.OpenAiChatFim
            };
            _working.Profiles.Add(newProfile);
            RebuildList(newProfile.Id);
        }

        private void OnDuplicateProfileClick(object sender, RoutedEventArgs e)
        {
            if (_selectedProfile == null)
            {
                return;
            }

            SaveEditorIntoProfile(_selectedProfile);
            ModelProfile copy = _selectedProfile.Clone(true);
            copy.Name = _selectedProfile.Name + " (副本)";
            _working.Profiles.Add(copy);
            RebuildList(copy.Id);
        }

        private void OnDeleteProfileClick(object sender, RoutedEventArgs e)
        {
            if (_selectedProfile == null)
            {
                return;
            }

            if (_working.Profiles.Count <= 1)
            {
                StatusTextBlock.Text = "至少需要保留一个模型配置。";
                return;
            }

            _working.Profiles.Remove(_selectedProfile);
            RebuildList(_working.Profiles[0].Id);
        }

        private void OnFetchModelsClick(object sender, RoutedEventArgs e)
        {
            if (_selectedProfile != null)
            {
                SaveEditorIntoProfile(_selectedProfile);
            }

            string baseUrl = (BaseUrlTextBox.Text ?? string.Empty).Trim();
            string apiKey = GetCurrentApiKey();
            string extraHeaders = (ExtraHeadersTextBox.Text ?? string.Empty).Trim();
            bool useOllamaNative = CompletionModeComboBox.SelectedIndex == (int)CompletionApiMode.OllamaGenerateFim
                                   && baseUrl.IndexOf("/v1", StringComparison.OrdinalIgnoreCase) < 0;

            CancelFetch();
            var cts = new CancellationTokenSource();
            _fetchCts = cts;

            FetchModelsButton.IsEnabled = false;
            StatusTextBlock.Text = "正在测试连接并拉取模型列表...";

            _ = System.Threading.Tasks.Task.Run(async delegate
            {
                try
                {
                    List<string> models = await _client.FetchModelsAsync(baseUrl, apiKey, extraHeaders, useOllamaNative, cts.Token).ConfigureAwait(false);
                    _ = Dispatcher.BeginInvoke(new Action(() =>
                    {
                        string prevChat = ChatModelComboBox.Text;
                        string prevComp = CompletionModelComboBox.Text;
                        ChatModelComboBox.Items.Clear();
                        CompletionModelComboBox.Items.Clear();
                        foreach (string m in models)
                        {
                            ChatModelComboBox.Items.Add(m);
                            CompletionModelComboBox.Items.Add(m);
                        }
                        ChatModelComboBox.Text = string.IsNullOrWhiteSpace(prevChat) && models.Count > 0 ? models[0] : prevChat;
                        CompletionModelComboBox.Text = prevComp;
                        StatusTextBlock.Text = "连接成功！共拉取到 " + models.Count + " 个模型。";
                        FetchModelsButton.IsEnabled = true;
                    }));
                }
                catch (OperationCanceledException)
                {
                    // Window closed or superseded by a newer request.
                }
                catch (Exception ex)
                {
                    _ = Dispatcher.BeginInvoke(new Action(() =>
                    {
                        StatusTextBlock.Text = "连接失败：" + ex.Message;
                        FetchModelsButton.IsEnabled = true;
                    }));
                }
                finally
                {
                    if (ReferenceEquals(_fetchCts, cts))
                    {
                        _fetchCts = null;
                    }
                    cts.Dispose();
                }
            });
        }

        private void OnShowApiKeyChanged(object sender, RoutedEventArgs e)
        {
            if (ShowApiKeyCheckBox.IsChecked == true)
            {
                ApiKeyPlainTextBox.Text = ApiKeyPasswordBox.Password;
                ApiKeyPasswordBox.Visibility = Visibility.Collapsed;
                ApiKeyPlainTextBox.Visibility = Visibility.Visible;
            }
            else
            {
                ApiKeyPasswordBox.Password = ApiKeyPlainTextBox.Text;
                ApiKeyPlainTextBox.Visibility = Visibility.Collapsed;
                ApiKeyPasswordBox.Visibility = Visibility.Visible;
            }
        }

        private void OnShowCompletionApiKeyChanged(object sender, RoutedEventArgs e)
        {
            if (ShowCompletionApiKeyCheckBox.IsChecked == true)
            {
                CompletionApiKeyPlainTextBox.Text = CompletionApiKeyPasswordBox.Password;
                CompletionApiKeyPasswordBox.Visibility = Visibility.Collapsed;
                CompletionApiKeyPlainTextBox.Visibility = Visibility.Visible;
            }
            else
            {
                CompletionApiKeyPasswordBox.Password = CompletionApiKeyPlainTextBox.Text;
                CompletionApiKeyPlainTextBox.Visibility = Visibility.Collapsed;
                CompletionApiKeyPasswordBox.Visibility = Visibility.Visible;
            }
        }

        private string GetCurrentApiKey()
        {
            return ShowApiKeyCheckBox.IsChecked == true
                ? (ApiKeyPlainTextBox.Text ?? string.Empty)
                : (ApiKeyPasswordBox.Password ?? string.Empty);
        }

        private void SetCurrentApiKey(string key)
        {
            string value = key ?? string.Empty;
            ApiKeyPasswordBox.Password = value;
            ApiKeyPlainTextBox.Text = value;
        }

        private string GetCurrentCompletionApiKey()
        {
            return ShowCompletionApiKeyCheckBox.IsChecked == true
                ? (CompletionApiKeyPlainTextBox.Text ?? string.Empty)
                : (CompletionApiKeyPasswordBox.Password ?? string.Empty);
        }

        private void SetCurrentCompletionApiKey(string key)
        {
            string value = key ?? string.Empty;
            CompletionApiKeyPasswordBox.Password = value;
            CompletionApiKeyPlainTextBox.Text = value;
        }

        // ---------------------- Tab 2: Custom Slash Commands ----------------------

        private void RebuildCustomCommandsList(int selectIndex)
        {
            _suppressCommandSelectionSave = true;
            try
            {
                CustomCommandsListBox.Items.Clear();
                for (int i = 0; i < _working.CustomCommands.Count; i++)
                {
                    CustomCommandsListBox.Items.Add(_working.CustomCommands[i]);
                }

                if (CustomCommandsListBox.Items.Count > 0)
                {
                    int clamped = Math.Max(0, Math.Min(selectIndex, CustomCommandsListBox.Items.Count - 1));
                    CustomCommandsListBox.SelectedIndex = clamped;
                    _selectedCommand = CustomCommandsListBox.SelectedItem as CustomSlashCommand;
                    SetCommandEditorEnabled(true);
                    PopulateCommandEditor(_selectedCommand);
                }
                else
                {
                    _selectedCommand = null;
                    ClearCommandEditor();
                    SetCommandEditorEnabled(false);
                }
            }
            finally
            {
                _suppressCommandSelectionSave = false;
            }
        }

        private void OnCustomCommandSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressCommandSelectionSave)
            {
                return;
            }

            if (_selectedCommand != null)
            {
                SaveEditorIntoCommand(_selectedCommand);
                CustomCommandsListBox.Items.Refresh();
            }

            _selectedCommand = CustomCommandsListBox.SelectedItem as CustomSlashCommand;
            if (_selectedCommand != null)
            {
                SetCommandEditorEnabled(true);
                PopulateCommandEditor(_selectedCommand);
            }
            else
            {
                ClearCommandEditor();
                SetCommandEditorEnabled(false);
            }
        }

        private void SetCommandEditorEnabled(bool enabled)
        {
            CommandNameTextBox.IsEnabled = enabled;
            CommandDescriptionTextBox.IsEnabled = enabled;
            CommandModeComboBox.IsEnabled = enabled;
            CommandForceContextCheckBox.IsEnabled = enabled;
            CommandTemplateTextBox.IsEnabled = enabled;
        }

        private void ClearCommandEditor()
        {
            CommandNameTextBox.Text = string.Empty;
            CommandDescriptionTextBox.Text = string.Empty;
            CommandModeComboBox.SelectedIndex = 0;
            CommandForceContextCheckBox.IsChecked = true;
            CommandTemplateTextBox.Text = string.Empty;
        }

        private void PopulateCommandEditor(CustomSlashCommand cmd)
        {
            if (cmd == null)
            {
                return;
            }

            CommandNameTextBox.Text = cmd.Command ?? string.Empty;
            CommandDescriptionTextBox.Text = cmd.Description ?? string.Empty;
            CommandForceContextCheckBox.IsChecked = cmd.ForceIncludeContext;
            CommandTemplateTextBox.Text = cmd.PromptTemplate ?? string.Empty;

            string mode = (cmd.PreferredMode ?? string.Empty).Trim().ToLowerInvariant();
            if (mode == "chat")
            {
                CommandModeComboBox.SelectedIndex = 1;
            }
            else if (mode == "agent")
            {
                CommandModeComboBox.SelectedIndex = 2;
            }
            else
            {
                CommandModeComboBox.SelectedIndex = 0;
            }
        }

        private void SaveEditorIntoCommand(CustomSlashCommand cmd)
        {
            if (cmd == null)
            {
                return;
            }

            string normalized = CustomSlashCommand.NormalizeCommandName(CommandNameTextBox.Text);
            cmd.Command = string.IsNullOrEmpty(normalized) ? (CommandNameTextBox.Text ?? string.Empty).Trim() : normalized;
            cmd.Description = (CommandDescriptionTextBox.Text ?? string.Empty).Trim();
            cmd.ForceIncludeContext = CommandForceContextCheckBox.IsChecked == true;
            cmd.PromptTemplate = CommandTemplateTextBox.Text ?? string.Empty;

            ComboBoxItem modeItem = CommandModeComboBox.SelectedItem as ComboBoxItem;
            cmd.PreferredMode = modeItem == null ? string.Empty : ((modeItem.Tag as string) ?? string.Empty);
        }

        private void OnAddCommandClick(object sender, RoutedEventArgs e)
        {
            if (_selectedCommand != null)
            {
                SaveEditorIntoCommand(_selectedCommand);
            }

            var newCmd = new CustomSlashCommand
            {
                Command = "/custom",
                Description = "新建自定义指令模板",
                PromptTemplate = "请根据以下 {{language}} 代码（{{file}}）完成以下任务：{{input}}",
                ForceIncludeContext = true,
                PreferredMode = string.Empty
            };
            _working.CustomCommands.Add(newCmd);
            RebuildCustomCommandsList(_working.CustomCommands.Count - 1);
            CommandNameTextBox.Focus();
            CommandNameTextBox.SelectAll();
        }

        private void OnDuplicateCommandClick(object sender, RoutedEventArgs e)
        {
            if (_selectedCommand == null)
            {
                return;
            }

            SaveEditorIntoCommand(_selectedCommand);
            CustomSlashCommand copy = _selectedCommand.Clone(true);
            copy.Command = (copy.Command ?? "/custom") + "2";
            copy.Description = (copy.Description ?? string.Empty) + " (副本)";
            _working.CustomCommands.Add(copy);
            RebuildCustomCommandsList(_working.CustomCommands.Count - 1);
        }

        private void OnDeleteCommandClick(object sender, RoutedEventArgs e)
        {
            if (_selectedCommand == null)
            {
                return;
            }

            int idx = _working.CustomCommands.IndexOf(_selectedCommand);
            _working.CustomCommands.Remove(_selectedCommand);
            RebuildCustomCommandsList(Math.Max(0, idx - 1));
        }

        private void OnResetCommandsClick(object sender, RoutedEventArgs e)
        {
            _working.CustomCommands = PluginSettings.CreateDefaultCustomCommands();
            RebuildCustomCommandsList(0);
            StatusTextBlock.Text = "已恢复示例自定义 Slash 指令（点击“保存并应用”生效）。";
        }

        // ---------------------- Tab 3: Shortcuts ----------------------

        private void PopulateShortcuts(ShortcutSettings s)
        {
            ShortcutSettings safe = s ?? ShortcutSettings.CreateDefault();
            SendWithCtrlEnterCheckBox.IsChecked = safe.SendWithCtrlEnter;
            EnableTabAcceptCheckBox.IsChecked = safe.EnableTabAcceptCompletion;
            EnableWordAcceptCheckBox.IsChecked = safe.EnableWordAcceptCompletion;

            ShortcutNewSessionTextBox.Text = safe.NewSessionShortcut ?? string.Empty;
            ShortcutToggleHistoryTextBox.Text = safe.ToggleHistoryShortcut ?? string.Empty;
            ShortcutExportMdTextBox.Text = safe.ExportMarkdownShortcut ?? string.Empty;
            ShortcutSwitchModeTextBox.Text = safe.SwitchModeShortcut ?? string.Empty;
            ShortcutFocusInputTextBox.Text = safe.FocusInputShortcut ?? string.Empty;
            ShortcutClearSessionTextBox.Text = safe.ClearSessionShortcut ?? string.Empty;
            ShortcutOpenSettingsTextBox.Text = safe.OpenSettingsShortcut ?? string.Empty;
        }

        private void SaveShortcutsIntoWorking()
        {
            var s = new ShortcutSettings
            {
                SendWithCtrlEnter = SendWithCtrlEnterCheckBox.IsChecked == true,
                EnableTabAcceptCompletion = EnableTabAcceptCheckBox.IsChecked == true,
                EnableWordAcceptCompletion = EnableWordAcceptCheckBox.IsChecked == true,
                NewSessionShortcut = (ShortcutNewSessionTextBox.Text ?? string.Empty).Trim(),
                ToggleHistoryShortcut = (ShortcutToggleHistoryTextBox.Text ?? string.Empty).Trim(),
                ExportMarkdownShortcut = (ShortcutExportMdTextBox.Text ?? string.Empty).Trim(),
                SwitchModeShortcut = (ShortcutSwitchModeTextBox.Text ?? string.Empty).Trim(),
                FocusInputShortcut = (ShortcutFocusInputTextBox.Text ?? string.Empty).Trim(),
                ClearSessionShortcut = (ShortcutClearSessionTextBox.Text ?? string.Empty).Trim(),
                OpenSettingsShortcut = (ShortcutOpenSettingsTextBox.Text ?? string.Empty).Trim()
            };
            _working.Shortcuts = s;
        }

        private void OnShortcutCapturePreviewKeyDown(object sender, KeyEventArgs e)
        {
            TextBox box = sender as TextBox;
            if (box == null)
            {
                return;
            }

            Key actualKey = e.Key == Key.System ? e.SystemKey : e.Key;
            if (actualKey == Key.Tab)
            {
                return;
            }

            e.Handled = true;

            if ((actualKey == Key.Back || actualKey == Key.Delete) && Keyboard.Modifiers == ModifierKeys.None)
            {
                box.Text = string.Empty;
                return;
            }

            string formatted = ShortcutHelper.FormatKeyGesture(Keyboard.Modifiers, actualKey);
            if (!string.IsNullOrEmpty(formatted))
            {
                box.Text = formatted;
            }
        }

        private void OnResetShortcutsClick(object sender, RoutedEventArgs e)
        {
            PopulateShortcuts(ShortcutSettings.CreateDefault());
            StatusTextBlock.Text = "已恢复默认快捷键（点击“保存并应用”生效）。";
        }

        private void OnOpenVsKeyboardSettingsClick(object sender, RoutedEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            bool ok = EditorService.OpenVsKeyboardOptionsOnUIThread();
            if (!ok)
            {
                StatusTextBlock.Text = "无法自动打开，请手动进入：工具 → 选项 → 环境 → 键盘。";
            }
            else
            {
                StatusTextBlock.Text = "已打开 Visual Studio 选项窗口（搜索 OpenAiStudioVS 即可自定义全局快捷键）。";
            }
        }

        // ---------------------- Save / Cancel ----------------------

        private void OnSaveClick(object sender, RoutedEventArgs e)
        {
            if (_selectedProfile != null)
            {
                SaveEditorIntoProfile(_selectedProfile);
                _working.ActiveProfileId = _selectedProfile.Id;
            }

            if (_selectedCommand != null)
            {
                SaveEditorIntoCommand(_selectedCommand);
            }

            SaveShortcutsIntoWorking();

            _working.EnableAutoCompletion = EnableAutoCompletionCheckBox.IsChecked == true;
            _working.EnableAgentAutoApply = EnableAutoApplyCheckBox.IsChecked == true;
            _working.EnableFileLog = EnableFileLogCheckBox.IsChecked == true;
            _working.AutoLoadProjectRules = AutoLoadProjectRulesCheckBox.IsChecked == true;
            _working.CustomSystemPrompt = (CustomSystemPromptTextBox.Text ?? string.Empty).Trim();

            if (int.TryParse(DebounceTextBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int debounce))
            {
                _working.CompletionDebounceMs = debounce;
            }
            if (int.TryParse(MaxLinesTextBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int maxLines))
            {
                _working.MaxCompletionLines = maxLines;
            }
            if (int.TryParse(MaxHistoryMessagesTextBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int maxHistory) && maxHistory >= 0)
            {
                _working.MaxHistoryMessages = maxHistory;
            }
            if (int.TryParse(MaxAgentIterationsTextBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int maxAgentSteps) && maxAgentSteps >= 0)
            {
                _working.MaxAgentIterations = maxAgentSteps;
            }

            SettingsStore.Instance.Save(_working);
            DialogResult = true;
            Close();
        }

        private void OnCancelClick(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
