using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.Shell;

namespace OpenAiStudioVS.Settings
{
    [Guid(PackageGuids.OptionsPageGuidString)]
    [ComVisible(true)]
    public class OptionsPage : DialogPage
    {
        [Category("模型配置概览")]
        [DisplayName("当前模型配置名")]
        [Description("当前激活的模型配置文件名称。完整的添加/编辑/测试连接请通过“工具 → OpenAI Studio 模型设置...”打开专用管理窗口。")]
        [ReadOnly(true)]
        public string ActiveProfileName { get; set; } = string.Empty;

        [Category("模型配置概览")]
        [DisplayName("当前 API Base URL")]
        [Description("当前激活配置的接口地址。")]
        [ReadOnly(true)]
        public string ActiveBaseUrl { get; set; } = string.Empty;

        [Category("模型配置概览")]
        [DisplayName("配置文件路径")]
        [Description("所有模型配置及 DPAPI 加密密钥均保存于此本地文件。")]
        [ReadOnly(true)]
        public string SettingsPath { get; set; } = string.Empty;

        [Category("代码补全")]
        [DisplayName("启用自动幽灵文本补全")]
        [Description("在编辑器中输入停顿后自动触发行内灰字（FIM）补全，Tab 接受，Esc 取消。")]
        public bool EnableAutoCompletion { get; set; } = true;

        [Category("代码补全")]
        [DisplayName("补全防抖延迟 (毫秒)")]
        [Description("停止输入后等待多少毫秒再发送补全请求（最低 100ms）。")]
        public int CompletionDebounceMs { get; set; } = 450;

        [Category("代码补全")]
        [DisplayName("最大补全行数")]
        [Description("单次行内幽灵文本允许展示的最大行数。")]
        public int MaxCompletionLines { get; set; } = 12;

        [Category("对话与快捷键")]
        [DisplayName("使用 Ctrl+Enter 发送消息")]
        [Description("开启后 Ctrl+Enter 发送、Enter 换行；关闭后 Enter 发送、Shift+Enter 换行。")]
        public bool SendWithCtrlEnter { get; set; } = false;

        [Category("对话与快捷键")]
        [DisplayName("自动加载项目规则文件")]
        [Description("开启后自动读取解决方案根目录下的 .openaistudio.md / AGENTS.md / CLAUDE.md / .cursorrules 并注入系统提示词。")]
        public bool AutoLoadProjectRules { get; set; } = true;

        [Category("智能体与日志")]
        [DisplayName("Agent 默认自动应用修改")]
        [Description("关闭时，Agent 的文件修改会先生成 Diff 预览卡片供人工确认；开启后将直接写入文件（已打开文件支持 Ctrl+Z 撤销）。")]
        public bool EnableAgentAutoApply { get; set; } = false;

        [Category("对话与快捷键")]
        [DisplayName("使用 Ctrl+Enter 发送消息")]
        [Description("开启后 Ctrl+Enter 发送、Enter 换行；关闭后 Enter 发送、Shift+Enter 换行。")]
        public bool SendWithCtrlEnter { get; set; } = false;

        [Category("对话与快捷键")]
        [DisplayName("自动加载项目规则文件")]
        [Description("开启后自动读取解决方案根目录下的 .openaistudio.md / AGENTS.md / CLAUDE.md / .cursorrules 并注入系统提示词。")]
        public bool AutoLoadProjectRules { get; set; } = true;

        [Category("智能体与日志")]
        [DisplayName("启用本地文件日志")]
        [Description("开启后日志将同时写入 %LOCALAPPDATA%\\OpenAiStudioVS\\plugin.log。")]
        public bool EnableFileLog { get; set; } = false;

        public override void LoadSettingsFromStorage()
        {
            PluginSettings settings = SettingsStore.Instance.Current;
            ModelProfile active = settings.GetActiveProfile();

            ActiveProfileName = active == null ? "(未配置)" : active.Name;
            ActiveBaseUrl = active == null ? string.Empty : active.BaseUrl;
            SettingsPath = SettingsStore.Instance.SettingsFilePath;

            EnableAutoCompletion = settings.EnableAutoCompletion;
            CompletionDebounceMs = settings.CompletionDebounceMs;
            MaxCompletionLines = settings.MaxCompletionLines;
            EnableAgentAutoApply = settings.EnableAgentAutoApply;
            EnableFileLog = settings.EnableFileLog;
            SendWithCtrlEnter = settings.Shortcuts != null && settings.Shortcuts.SendWithCtrlEnter;
            AutoLoadProjectRules = settings.AutoLoadProjectRules;
        }

        public override void SaveSettingsToStorage()
        {
            PluginSettings settings = SettingsStore.Instance.Current;
            settings.EnableAutoCompletion = EnableAutoCompletion;
            settings.CompletionDebounceMs = CompletionDebounceMs;
            settings.MaxCompletionLines = MaxCompletionLines;
            settings.EnableAgentAutoApply = EnableAgentAutoApply;
            settings.EnableFileLog = EnableFileLog;
            if (settings.Shortcuts == null)
            {
                settings.Shortcuts = ShortcutSettings.CreateDefault();
            }
            settings.Shortcuts.SendWithCtrlEnter = SendWithCtrlEnter;
            settings.AutoLoadProjectRules = AutoLoadProjectRules;
            SettingsStore.Instance.Save(settings);
        }
    }
}
