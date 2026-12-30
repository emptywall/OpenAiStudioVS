using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using OpenAiStudioVS.Infrastructure;

namespace OpenAiStudioVS.Settings
{
    public sealed class SettingsStore
    {
        private const string DpapiPrefix = "dpapi:";
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("OpenAiStudioVS.KeyProtection.v1");
        private static readonly object Gate = new object();
        private static SettingsStore _instance;

        private PluginSettings _current;

        public event EventHandler SettingsChanged;

        public string SettingsFilePath { get; }

        private SettingsStore()
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "OpenAiStudioVS");
            SettingsFilePath = Path.Combine(dir, "settings.json");
            _current = LoadInternal();
            OutputLogger.EnableFileLog = _current.EnableFileLog;
        }

        public static SettingsStore Instance
        {
            get
            {
                lock (Gate)
                {
                    if (_instance == null)
                    {
                        _instance = new SettingsStore();
                    }
                    return _instance;
                }
            }
        }

        public PluginSettings Current
        {
            get
            {
                lock (Gate)
                {
                    return _current.Clone();
                }
            }
        }

        public ModelProfile GetActiveProfile()
        {
            lock (Gate)
            {
                ModelProfile active = _current.GetActiveProfile();
                return active == null ? null : active.Clone(false);
            }
        }

        public void Save(PluginSettings settings)
        {
            if (settings == null)
            {
                throw new ArgumentNullException(nameof(settings));
            }

            PluginSettings normalized = settings.Clone();
            if (normalized.Profiles == null || normalized.Profiles.Count == 0)
            {
                normalized = PluginSettings.CreateDefault();
            }

            if (normalized.CompletionDebounceMs < 100)
            {
                normalized.CompletionDebounceMs = 100;
            }
            if (normalized.MaxCompletionLines < 1)
            {
                normalized.MaxCompletionLines = 1;
            }
            if (normalized.CompletionTimeoutSeconds < 3)
            {
                normalized.CompletionTimeoutSeconds = 3;
            }
            if (normalized.ChatTimeoutSeconds < 15)
            {
                normalized.ChatTimeoutSeconds = 15;
            }
            if (normalized.MaxHistoryMessages < 0)
            {
                normalized.MaxHistoryMessages = 0;
            }
            if (normalized.MaxAgentIterations < 0)
            {
                normalized.MaxAgentIterations = 0;
            }
            if (normalized.Shortcuts == null)
            {
                normalized.Shortcuts = ShortcutSettings.CreateDefault();
            }

            var cleanedCommands = new List<CustomSlashCommand>();
            if (normalized.CustomCommands != null)
            {
                foreach (CustomSlashCommand cmd in normalized.CustomCommands)
                {
                    if (cmd == null)
                    {
                        continue;
                    }
                    string normalizedName = CustomSlashCommand.NormalizeCommandName(cmd.Command);
                    if (string.IsNullOrEmpty(normalizedName))
                    {
                        continue;
                    }
                    CustomSlashCommand copy = cmd.Clone(false);
                    if (string.IsNullOrWhiteSpace(copy.Id))
                    {
                        copy.Id = Guid.NewGuid().ToString("N");
                    }
                    copy.Command = normalizedName;
                    copy.Description = (copy.Description ?? string.Empty).Trim();
                    copy.PromptTemplate = copy.PromptTemplate ?? string.Empty;
                    copy.PreferredMode = (copy.PreferredMode ?? string.Empty).Trim().ToLowerInvariant();
                    if (copy.PreferredMode != "chat" && copy.PreferredMode != "agent")
                    {
                        copy.PreferredMode = string.Empty;
                    }
                    cleanedCommands.Add(copy);
                }
            }
            normalized.CustomCommands = cleanedCommands;

            ModelProfile active = normalized.GetActiveProfile();
            if (active != null)
            {
                normalized.ActiveProfileId = active.Id;
            }

            PluginSettings toPersist = normalized.Clone();
            foreach (ModelProfile p in toPersist.Profiles)
            {
                p.EncryptedApiKey = ProtectSecret(p.ApiKey);
                p.EncryptedCompletionApiKey = ProtectSecret(p.CompletionApiKey);
            }

            lock (Gate)
            {
                string dir = Path.GetDirectoryName(SettingsFilePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string json = JsonConvert.SerializeObject(toPersist, Formatting.Indented);
                File.WriteAllText(SettingsFilePath, json, Encoding.UTF8);

                _current = normalized;
                OutputLogger.EnableFileLog = _current.EnableFileLog;
            }

            OutputLogger.Info("Settings", "Saved settings with " + normalized.Profiles.Count + " profile(s).");
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }

        public void SetActiveProfile(string profileId)
        {
            PluginSettings settings = Current;
            settings.ActiveProfileId = profileId ?? string.Empty;
            Save(settings);
        }

        private PluginSettings LoadInternal()
        {
            try
            {
                if (!File.Exists(SettingsFilePath))
                {
                    return PluginSettings.CreateDefault();
                }

                string json = File.ReadAllText(SettingsFilePath, Encoding.UTF8);
                PluginSettings loaded = JsonConvert.DeserializeObject<PluginSettings>(json);
                if (loaded == null || loaded.Profiles == null || loaded.Profiles.Count == 0)
                {
                    return PluginSettings.CreateDefault();
                }

                bool needsUpgrade = false;
                foreach (ModelProfile p in loaded.Profiles)
                {
                    if (string.IsNullOrWhiteSpace(p.Id))
                    {
                        p.Id = Guid.NewGuid().ToString("N");
                        needsUpgrade = true;
                    }

                    p.ApiKey = UnprotectSecret(p.EncryptedApiKey, out bool keyWasPlaintext);
                    p.CompletionApiKey = UnprotectSecret(p.EncryptedCompletionApiKey, out bool compWasPlaintext);
                    if (keyWasPlaintext || compWasPlaintext)
                    {
                        needsUpgrade = true;
                    }
                }

                if (needsUpgrade)
                {
                    try
                    {
                        PluginSettings upgradeCopy = loaded.Clone();
                        foreach (ModelProfile p in upgradeCopy.Profiles)
                        {
                            p.EncryptedApiKey = ProtectSecret(p.ApiKey);
                            p.EncryptedCompletionApiKey = ProtectSecret(p.CompletionApiKey);
                        }
                        File.WriteAllText(SettingsFilePath, JsonConvert.SerializeObject(upgradeCopy, Formatting.Indented), Encoding.UTF8);
                    }
                    catch
                    {
                        // Non-fatal; keep loaded in-memory keys.
                    }
                }

                if (loaded.Shortcuts == null)
                {
                    loaded.Shortcuts = ShortcutSettings.CreateDefault();
                }
                if (loaded.CustomCommands == null)
                {
                    loaded.CustomCommands = PluginSettings.CreateDefaultCustomCommands();
                }
                if (loaded.MaxHistoryMessages < 0)
                {
                    loaded.MaxHistoryMessages = 0;
                }
                if (loaded.MaxAgentIterations < 0)
                {
                    loaded.MaxAgentIterations = 0;
                }

                return loaded;
            }
            catch (Exception ex)
            {
                OutputLogger.Error("Settings", "Failed to load settings.json; falling back to defaults.", ex);
                return PluginSettings.CreateDefault();
            }
        }

        private static string ProtectSecret(string plaintext)
        {
            if (string.IsNullOrEmpty(plaintext))
            {
                return string.Empty;
            }

            try
            {
                byte[] raw = Encoding.UTF8.GetBytes(plaintext);
                byte[] encrypted = ProtectedData.Protect(raw, Entropy, DataProtectionScope.CurrentUser);
                return DpapiPrefix + Convert.ToBase64String(encrypted);
            }
            catch (Exception ex)
            {
                OutputLogger.Error("Settings", "DPAPI protection failed; leaving key empty on disk.", ex);
                return string.Empty;
            }
        }

        private static string UnprotectSecret(string stored, out bool wasPlaintext)
        {
            wasPlaintext = false;
            if (string.IsNullOrEmpty(stored))
            {
                return string.Empty;
            }

            if (!stored.StartsWith(DpapiPrefix, StringComparison.Ordinal))
            {
                // Allow manual plaintext entry in settings.json and upgrade it to DPAPI on next save.
                wasPlaintext = true;
                return stored;
            }

            try
            {
                string b64 = stored.Substring(DpapiPrefix.Length);
                byte[] encrypted = Convert.FromBase64String(b64);
                byte[] raw = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(raw);
            }
            catch (Exception ex)
            {
                OutputLogger.Error("Settings", "Failed to decrypt API key via DPAPI.", ex);
                return string.Empty;
            }
        }
    }
}
