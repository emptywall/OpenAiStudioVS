using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using OpenAiStudioVS.Services;
using OpenAiStudioVS.Settings;

namespace OpenAiStudioVS.Views
{
    public partial class SettingsWindow : Window
    {
        private readonly PluginSettings _working;
        private readonly LlmClient _client = new LlmClient();
        private ModelProfile _selected;
        private bool _suppressSelectionSave;

        public SettingsWindow()
        {
            InitializeComponent();
            _working = SettingsStore.Instance.Current;

            EnableAutoCompletionCheckBox.IsChecked = _working.EnableAutoCompletion;
            DebounceTextBox.Text = _working.CompletionDebounceMs.ToString(CultureInfo.InvariantCulture);
            MaxLinesTextBox.Text = _working.MaxCompletionLines.ToString(CultureInfo.InvariantCulture);
            EnableAutoApplyCheckBox.IsChecked = _working.EnableAgentAutoApply;
            EnableFileLogCheckBox.IsChecked = _working.EnableFileLog;

            RebuildList(_working.ActiveProfileId);
        }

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
                    _selected = ProfilesListBox.SelectedItem as ModelProfile;
                    PopulateEditor(_selected);
                }
                else
                {
                    _selected = null;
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

            if (_selected != null)
            {
                SaveEditorIntoProfile(_selected);
                ProfilesListBox.Items.Refresh();
            }

            _selected = ProfilesListBox.SelectedItem as ModelProfile;
            if (_selected != null)
            {
                PopulateEditor(_selected);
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
            CompletionApiKeyPasswordBox.Password = p.CompletionApiKey ?? string.Empty;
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
            p.CompletionApiKey = CompletionApiKeyPasswordBox.Password ?? string.Empty;
            p.CompletionModel = (CompletionModelComboBox.Text ?? string.Empty).Trim();
            if (int.TryParse(MaxCompletionTokensTextBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int maxComp) && maxComp > 0)
            {
                p.MaxCompletionTokens = maxComp;
            }
        }

        private void OnAddProfileClick(object sender, RoutedEventArgs e)
        {
            if (_selected != null)
            {
                SaveEditorIntoProfile(_selected);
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
            if (_selected == null)
            {
                return;
            }

            SaveEditorIntoProfile(_selected);
            ModelProfile copy = _selected.Clone(true);
            copy.Name = _selected.Name + " (副本)";
            _working.Profiles.Add(copy);
            RebuildList(copy.Id);
        }

        private void OnDeleteProfileClick(object sender, RoutedEventArgs e)
        {
            if (_selected == null)
            {
                return;
            }

            if (_working.Profiles.Count <= 1)
            {
                StatusTextBlock.Text = "至少需要保留一个模型配置。";
                return;
            }

            _working.Profiles.Remove(_selected);
            RebuildList(_working.Profiles[0].Id);
        }

        private void OnFetchModelsClick(object sender, RoutedEventArgs e)
        {
            if (_selected != null)
            {
                SaveEditorIntoProfile(_selected);
            }

            string baseUrl = (BaseUrlTextBox.Text ?? string.Empty).Trim();
            string apiKey = GetCurrentApiKey();
            string extraHeaders = (ExtraHeadersTextBox.Text ?? string.Empty).Trim();
            bool useOllamaNative = CompletionModeComboBox.SelectedIndex == (int)CompletionApiMode.OllamaGenerateFim
                                   && baseUrl.IndexOf("/v1", StringComparison.OrdinalIgnoreCase) < 0;

            FetchModelsButton.IsEnabled = false;
            StatusTextBlock.Text = "正在测试连接并拉取模型列表...";

            _ = System.Threading.Tasks.Task.Run(async delegate
            {
                try
                {
                    List<string> models = await _client.FetchModelsAsync(baseUrl, apiKey, extraHeaders, useOllamaNative, CancellationToken.None).ConfigureAwait(false);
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
                catch (Exception ex)
                {
                    _ = Dispatcher.BeginInvoke(new Action(() =>
                    {
                        StatusTextBlock.Text = "连接失败：" + ex.Message;
                        FetchModelsButton.IsEnabled = true;
                    }));
                }
            });
        }

        private void OnSaveClick(object sender, RoutedEventArgs e)
        {
            if (_selected != null)
            {
                SaveEditorIntoProfile(_selected);
                _working.ActiveProfileId = _selected.Id;
            }

            _working.EnableAutoCompletion = EnableAutoCompletionCheckBox.IsChecked == true;
            _working.EnableAgentAutoApply = EnableAutoApplyCheckBox.IsChecked == true;
            _working.EnableFileLog = EnableFileLogCheckBox.IsChecked == true;

            if (int.TryParse(DebounceTextBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int debounce))
            {
                _working.CompletionDebounceMs = debounce;
            }
            if (int.TryParse(MaxLinesTextBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int maxLines))
            {
                _working.MaxCompletionLines = maxLines;
            }

            SettingsStore.Instance.Save(_working);
            DialogResult = true;
            Close();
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

        private void OnCancelClick(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
