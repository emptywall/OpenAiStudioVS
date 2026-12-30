# OpenAI Studio for Visual Studio (`OpenAiStudioVS`)

面向 **Visual Studio 2026（18.x）与 Visual Studio 2022（17.x）** 的开源 AI 编程助手插件（VSIX）。

零额外运行时依赖（仅依赖 `Microsoft.VisualStudio.SDK` 与 `Microsoft.VSSDK.BuildTools`），避免 `WebView2` / `System.Memory` / `System.Text.Json` 在 `devenv.exe` 宿主中的版本绑定冲突；开箱支持接入任意 **OpenAI 兼容 API、第三方聚合网关（New API / One API / LiteLLM / OpenRouter）、DeepSeek 官方 API 以及本地 Ollama**。

---

## 核心功能

1. **流式 AI 对话窗口（Chat）与多会话历史管理**
   - 视图 → 其他窗口 → **OpenAI Studio 对话**（快捷键 `Ctrl+Alt+Y`），或从 **扩展 → OpenAI Studio** / 顶部 **OpenAI Studio** 工具栏打开
   - 支持 SSE 流式输出、DeepSeek / 推理模型 `reasoning_content` / `reasoning` 思考过程折叠展示
   - **本地持久化多会话管理**：每轮对话自动保存至 `%LOCALAPPDATA%\OpenAiStudioVS\sessions\`，重启 VS 自动恢复上次会话；点击顶栏 **历史 (N)** 可按标题搜索、筛选当前解决方案、切换、重命名、导出或删除历史会话
   - **会话导出 Markdown**：支持顶栏 **导出 MD**、**复制 MD**、历史列表选中 **导出**，以及 `/export` / `/copy` 指令，输出包含元信息表格、上下文引用、`<details>` 思考过程与工具调用 JSON 的完整 `.md` 文件
   - **消息操作与 Token 估算**：支持用户消息 **复制 / 编辑重发**、AI 回复 **复制全文 / 重新生成**；底部状态栏实时显示估算上下文 Token 数与消息条数
   - **`/` 斜杠指令实时提示与补全**：输入 `/`（或点快捷栏 **`/ 指令`**）弹出提示，支持 `↑↓` 选择、`Tab` 补全、`Enter` 执行、`Esc` 关闭：
     - 动作指令：`/new`、`/clear`、`/history`、`/export`、`/copy`、`/mode chat`、`/mode agent`、`/settings`、`/shortcuts`（`/shortcuts edit` 直达编辑页）、`/rules`、`/model [关键词]`、`/edit`、`/complete`、`/help`
     - 快捷提示指令：`/explain`、`/fix`、`/fix-errors`（读取 VS 错误列表）、`/commit`（读取 Git 变更生成提交信息）、`/refactor`、`/tests`、`/doc`、`/review`
   - **自定义 Slash 指令模板**：在 **设置 → 自定义指令 (/)** 中自由新增、复制、删除、恢复示例模板（内置 `/perf`、`/security`、`/translate` 示例），支持 `{{input}}`、`{{file}}`、`{{language}}`、`{{selection}}` 占位符、自动附带代码上下文开关以及预设执行模式（Chat/Agent）
   - **`@` 上下文与工作区目录/文件引用**：输入 `@`（或 `@file`、`@file:`、`@file 关键词`）自动弹出 `@file:`（可逐级浏览目录或引用整个目录/文件）、`@current`（当前打开文件）、`@selection`、`@workspace`、`@errors`（VS 错误列表）、`@git`（`git status` & `git diff`）
   - 输入框默认处于 **智能体 Agent** 模式（支持随时切换回 Chat）
   - 输入框上方附带常用快捷按钮栏（`/ 指令`、`@ 引用`、`解释`、`修复`、`修报错`、`生成Commit`、`重构`、`单测`、`审查`）
   - 每个回答代码块均提供：**复制**、**插入光标**、**替换选中**、**对比 Diff**（调用 VS 原生 `IVsDifferenceService`）

2. **智能体模式（Agent 工具调用 + Diff 审批）**
   - 支持模型自动调用工作区工具：`list_files`、`read_file`、`search_text`、`edit_file`、`write_file`、`get_errors`（读取 VS 错误列表）、`git_status`、`git_diff`、`open_file`（打开文件并跳转到指定行）
   - 所有文件访问均严格限制在当前解决方案根目录以内；Git 工具为只读操作
   - 默认关闭自动应用：Agent 修改先生成 **Diff 预览卡片**，点击 **查看 VS Diff** 核对后再点 **应用修改**
   - 目标文件已在 VS 中打开时直接修改 `ITextBuffer`，**原生支持 `Ctrl+Z` 撤销**

3. **项目规则自动加载与全局系统提示词**
   - 默认自动检测并加载解决方案根目录规则文件（按优先级：`.openaistudio.md`、`AGENTS.md`、`CLAUDE.md`、`.cursorrules`、`.github/copilot-instructions.md`）
   - 可在 **设置 → 规则与高级** 中开关自动加载、配置全局自定义系统提示词、历史上下文消息条数上限（默认 40 条，0 = 不限制）以及 **Agent 最大执行步数**（默认 25 步防死循环，0 = 不限制）

4. **快捷键定制**
   - **设置 → 快捷键** 支持：
     - 切换发送方式：`Enter 发送 / Shift+Enter 换行` 或 `Ctrl+Enter 发送 / Enter 换行`
     - 开关 `Tab` 整段接受与 `Ctrl+Right` 逐词接受幽灵文本补全
     - 自定义 7 个对话窗口内快捷操作（点击输入框直接按下组合键录入，Backspace/Delete 清除）
     - 一键打开 **Visual Studio 键盘快捷键设置** 调整全局 VSCT 命令快捷键

5. **内联选中代码修改（Inline Edit）**
   - 编辑器右键 → **AI 修改选中代码**（快捷键 `Ctrl+Shift+Alt+K`）
   - 流式预览修改结果，可手动微调、调用 VS Diff 窗口对比后一键应用

6. **多行幽灵文本代码补全（Inline Ghost-Text / FIM）**
   - 基于 `IAdornmentLayer` + `ILineTransformSourceProvider` + `IOleCommandTarget`
   - 多行灰字补全自动撑开行间距，不遮挡后续真实代码
   - 支持三种补全协议（且可与对话接口**独立配置** Base URL / API Key / Model）：
     - `OpenAI Chat FIM`（`/chat/completions`，通用性最好）
     - `OpenAI Legacy FIM`（`/completions` + `suffix`）
     - `Ollama 原生 FIM`（`/api/generate` + `suffix`，推荐搭配 `qwen2.5-coder:1.5b` / `deepseek-coder` / `starcoder2`）
   - 内置线程安全 LRU 缓存（64 条）和严格视图过滤（仅附加到真实代码文档主视图）

7. **多模型 / 多网关安全配置**
   - 菜单：**工具 → OpenAI Studio 模型设置...**
   - 支持新增 / 复制 / 删除多套配置并在对话窗口顶栏一键切换
   - 对话与补全 API Key 均支持明文“显示”切换，防止误粘 URL
   - 支持 **测试连接 & 拉取模型** 与自定义请求头 JSON（如网关租户头）
   - 所有 API Key 使用 **Windows DPAPI（`CurrentUser`）** 加密保存于 `%LOCALAPPDATA%\OpenAiStudioVS\settings.json`

---

## 常用第三方模型 / 网关配置示例

| 服务 | Base URL | 推荐补全模式 | 说明 |
| --- | --- | --- | --- |
| **DeepSeek 官方** | `https://api.deepseek.com/v1` | `OpenAI Chat FIM` 或独立填本地 Ollama | 对话模型 `deepseek-chat` / `deepseek-reasoner` |
| **New API / One API / LiteLLM** | `http://localhost:4000/v1`（按实际地址） | `OpenAI Chat FIM` 或 `Legacy FIM` | 填入网关生成的 API Key |
| **OpenRouter** | `https://openrouter.ai/api/v1` | `OpenAI Chat FIM` | 可在自定义请求头 JSON 添加 `HTTP-Referer` 等 |
| **本地 Ollama** | 对话 `http://localhost:11434/v1`；补全 `http://localhost:11434` | `Ollama 原生 FIM` | API Key 可留空；补全推荐 `qwen2.5-coder:1.5b` |

---

## 默认快捷键一览

### Visual Studio 全局快捷键
| 功能 | 默认快捷键 | 作用域 |
| --- | --- | --- |
| 打开 OpenAI Studio 对话窗口 | `Ctrl+Alt+Y` | 全局 |
| AI 修改选中代码 | `Ctrl+Shift+Alt+K` | 文本编辑器 |
| 手动触发行内代码补全 | `Ctrl+Shift+Alt+L` | 文本编辑器 |
| 接受全部幽灵文本补全 | `Tab` | 补全激活时（可在设置中关闭） |
| 逐词接受幽灵文本补全 | `Ctrl+Right` | 补全激活时（可在设置中关闭） |
| 取消幽灵文本补全 | `Esc` | 补全激活时 |

### 对话窗口内快捷键（均可在“设置 → 快捷键”中自定义）
| 功能 | 默认快捷键 |
| --- | --- |
| 新建会话 | `Ctrl+N` |
| 展开 / 收起历史会话 | `Ctrl+H` |
| 导出当前会话为 Markdown | `Ctrl+Shift+E` |
| 切换 Chat / Agent 模式 | `Ctrl+Shift+M` |
| 聚焦输入框 | `Ctrl+L` |
| 清空当前会话 | `Ctrl+Shift+K` |
| 打开插件设置 | `Ctrl+,` |

（全局快捷键可在 **工具 → 选项 → 环境 → 键盘** 中自行调整；也可在 **设置 → 快捷键** 点击一键直达。）

---

## 在 Windows 上构建与安装 VSIX

> 要求：Visual Studio 2026（或 Visual Studio 2022 17.14+），安装 **Visual Studio 扩展开发（Visual Studio extension development）** 工作负载。

### 方式一：Visual Studio 直接打开编译（推荐调试）
1. 将本目录 `OpenAiStudioVS` 复制到 Windows 电脑。
2. 用 Visual Studio 2026 打开 `OpenAiStudioVS.sln`。
3. 首次打开等待 NuGet 自动还原（`Microsoft.VisualStudio.SDK` 与 `Microsoft.VSSDK.BuildTools`）。
4. 按 `F5` 可在实验实例（`/RootSuffix Exp`）中直接启动调试；或切到 `Release` 生成后在 `bin\Release\net472\` 找到 `OpenAiStudioVS.vsix`，双击安装。

### 方式二：命令行一键构建
在 PowerShell 中执行：
```powershell
cd OpenAiStudioVS
.\build.ps1 -Configuration Release
```
构建成功后双击输出提示中的 `.vsix` 文件即可安装到 Visual Studio 2026 / 2022。

### 方式三：GitHub Actions 自动打包
项目已包含 `.github/workflows/build-vsix.yml`。推送到 GitHub 仓库后会自动在 `windows-latest` 上编译 Release 版并上传 `OpenAiStudioVS-vsix` 工件。

---

## 参考的开源项目

本项目架构参考了以下活跃的 Visual Studio 2022 / 2026 开源 AI 插件：
- [`zmy15/DeepSeek-for-VisualStudio`](https://github.com/zmy15/DeepSeek-for-VisualStudio)：VS 2022/2026 Chat、Agent 工具调用与内联补全实现
- [`profanter-dev/ollama-code-completions`](https://github.com/profanter-dev/ollama-code-completions)：基于 `IAdornmentLayer` + `ILineTransformSourceProvider` + `IOleCommandTarget` 的多行 FIM 幽灵文本补全方案
- [`jeffdapaz/VisualChatGPTStudio`](https://github.com/jeffdapaz/VisualChatGPTStudio)：VS 2022/2026 多模型对话与主题适配实践
- [`iqmeta/copilot-ollama-multi-provider-ai-proxy`](https://github.com/iqmeta/copilot-ollama-multi-provider-ai-proxy)：面向 VS 2026 Copilot 的多提供商本地代理思路
