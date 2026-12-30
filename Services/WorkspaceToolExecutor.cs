using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace OpenAiStudioVS.Services
{
    public sealed class WorkspaceToolExecutor
    {
        private static readonly HashSet<string> IgnoredDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".git", ".vs", "bin", "obj", "node_modules", "packages", ".idea", "dist", "build"
        };

        private static readonly HashSet<string> BinaryExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".exe", ".dll", ".pdb", ".png", ".jpg", ".jpeg", ".gif", ".ico", ".zip", ".7z", ".nupkg", ".vsix", ".lib", ".obj", ".bin", ".pdf"
        };

        private readonly string _solutionRoot;
        private readonly bool _autoApply;
        private readonly Action<PendingFileEdit> _onPendingEdit;

        public WorkspaceToolExecutor(string solutionRoot, bool autoApply, Action<PendingFileEdit> onPendingEdit)
        {
            _solutionRoot = solutionRoot ?? string.Empty;
            _autoApply = autoApply;
            _onPendingEdit = onPendingEdit;
        }

        public static List<string> ListRelativeFiles(string solutionRoot, int maxResults = 400)
        {
            var result = new List<string>();
            if (string.IsNullOrWhiteSpace(solutionRoot) || !Directory.Exists(solutionRoot))
            {
                return result;
            }

            var helper = new WorkspaceToolExecutor(solutionRoot, false, null);
            var absFiles = new List<string>();
            helper.CollectFiles(solutionRoot, absFiles, Math.Max(1, Math.Min(1000, maxResults)));
            for (int i = 0; i < absFiles.Count; i++)
            {
                result.Add(EditorService.GetRelativePath(solutionRoot, absFiles[i]));
            }
            return result;
        }

        public static List<string> ListRelativeDirectories(string solutionRoot, int maxResults = 300)
        {
            var result = new List<string>();
            if (string.IsNullOrWhiteSpace(solutionRoot) || !Directory.Exists(solutionRoot))
            {
                return result;
            }

            var helper = new WorkspaceToolExecutor(solutionRoot, false, null);
            var absDirs = new List<string>();
            helper.CollectDirectories(solutionRoot, absDirs, Math.Max(1, Math.Min(1000, maxResults)));
            for (int i = 0; i < absDirs.Count; i++)
            {
                string rel = EditorService.GetRelativePath(solutionRoot, absDirs[i]).Replace('\\', '/').Trim('/');
                if (!string.IsNullOrEmpty(rel))
                {
                    result.Add(rel + "/");
                }
            }
            result.Sort(StringComparer.OrdinalIgnoreCase);
            return result;
        }

        public static string TryBuildDirectoryContext(
            string solutionRoot,
            string relativeDir,
            int maxListedFiles = 100,
            int maxPreviewFiles = 6,
            int maxTotalChars = 18000)
        {
            if (string.IsNullOrWhiteSpace(solutionRoot) || string.IsNullOrWhiteSpace(relativeDir))
            {
                return null;
            }

            try
            {
                var helper = new WorkspaceToolExecutor(solutionRoot, false, null);
                string fullDir = helper.ResolveSafePath(relativeDir);
                if (!Directory.Exists(fullDir))
                {
                    return null;
                }

                var absFiles = new List<string>();
                helper.CollectFiles(fullDir, absFiles, Math.Max(1, maxListedFiles));

                string normDir = EditorService.GetRelativePath(solutionRoot, fullDir).Replace('\\', '/').Trim('/');
                if (string.IsNullOrEmpty(normDir) || normDir == ".")
                {
                    normDir = "/";
                }
                else
                {
                    normDir += "/";
                }

                var sb = new StringBuilder();
                sb.AppendLine("引用目录（" + normDir + "，共 " + absFiles.Count + " 个文件）：");
                for (int i = 0; i < absFiles.Count; i++)
                {
                    sb.AppendLine("- " + EditorService.GetRelativePath(solutionRoot, absFiles[i]).Replace('\\', '/'));
                }
                sb.AppendLine();

                int previewCount = 0;
                for (int i = 0; i < absFiles.Count && previewCount < maxPreviewFiles && sb.Length < maxTotalChars; i++)
                {
                    string file = absFiles[i];
                    string ext = Path.GetExtension(file);
                    if (BinaryExtensions.Contains(ext))
                    {
                        continue;
                    }

                    try
                    {
                        var fi = new FileInfo(file);
                        if (fi.Length > 64 * 1024)
                        {
                            continue;
                        }

                        string content = File.ReadAllText(file, Encoding.UTF8);
                        int remaining = maxTotalChars - sb.Length;
                        if (remaining <= 120)
                        {
                            break;
                        }
                        if (content.Length > remaining)
                        {
                            content = content.Substring(0, remaining) + "\n// ... (目录内容已截断)";
                        }

                        string relFile = EditorService.GetRelativePath(solutionRoot, file).Replace('\\', '/');
                        sb.AppendLine("目录内文件预览（" + relFile + "）：");
                        sb.AppendLine("```");
                        sb.AppendLine(content);
                        sb.AppendLine("```");
                        sb.AppendLine();
                        previewCount++;
                    }
                    catch
                    {
                        // Skip unreadable file.
                    }
                }

                return sb.ToString();
            }
            catch
            {
                return null;
            }
        }

        private void CollectDirectories(string dir, List<string> output, int maxResults)
        {
            if (output.Count >= maxResults)
            {
                return;
            }

            try
            {
                foreach (string sub in Directory.GetDirectories(dir))
                {
                    string name = Path.GetFileName(sub);
                    if (IgnoredDirs.Contains(name))
                    {
                        continue;
                    }
                    output.Add(sub);
                    if (output.Count >= maxResults)
                    {
                        return;
                    }
                    CollectDirectories(sub, output, maxResults);
                    if (output.Count >= maxResults)
                    {
                        return;
                    }
                }
            }
            catch
            {
                // Skip inaccessible folders.
            }
        }

        public static string TryReadSafeFile(string solutionRoot, string relativePath, int maxChars = 16000)
        {
            if (string.IsNullOrWhiteSpace(solutionRoot) || string.IsNullOrWhiteSpace(relativePath))
            {
                return null;
            }

            try
            {
                var helper = new WorkspaceToolExecutor(solutionRoot, false, null);
                string fullPath = helper.ResolveSafePath(relativePath);
                if (!File.Exists(fullPath))
                {
                    return null;
                }

                string text = File.ReadAllText(fullPath, Encoding.UTF8);
                if (text.Length > maxChars)
                {
                    text = text.Substring(0, maxChars) + "\n// ... (内容过长已截断)";
                }
                return text;
            }
            catch
            {
                return null;
            }
        }

        public static JArray GetToolSchemas()
        {
            return new JArray
            {
                MakeTool("list_files", "列出解决方案工作区中的文件路径（自动忽略 bin/obj/.git/.vs/node_modules）。", new JObject
                {
                    ["sub_dir"] = Prop("string", "可选：相对解决方案根目录的子目录路径，留空表示根目录。"),
                    ["max_results"] = Prop("integer", "最大返回文件数，默认 150。")
                }),
                MakeTool("read_file", "读取工作区中指定文件的文本内容（支持行范围）。", new JObject
                {
                    ["path"] = Prop("string", "相对解决方案根目录的文件路径。"),
                    ["start_line"] = Prop("integer", "可选：起始行号（从 1 开始）。"),
                    ["end_line"] = Prop("integer", "可选：结束行号（包含）。")
                }, "path"),
                MakeTool("search_text", "在工作区文本文件中搜索指定关键字。", new JObject
                {
                    ["query"] = Prop("string", "要搜索的文本关键字（不区分大小写）。"),
                    ["max_results"] = Prop("integer", "最大匹配条数，默认 40。")
                }, "query"),
                MakeTool("edit_file", "对已有文件执行精确字符串替换。若未开启自动应用，将生成 Diff 卡片等待用户确认。", new JObject
                {
                    ["path"] = Prop("string", "相对解决方案根目录的文件路径。"),
                    ["old_text"] = Prop("string", "要替换的原始精确文本片段。"),
                    ["new_text"] = Prop("string", "替换后的新文本片段。"),
                    ["explanation"] = Prop("string", "本次修改的简短中文说明。")
                }, "path", "old_text", "new_text"),
                MakeTool("write_file", "新建文件或完整覆写文件。若未开启自动应用，将生成 Diff 卡片等待用户确认。", new JObject
                {
                    ["path"] = Prop("string", "相对解决方案根目录的文件路径。"),
                    ["content"] = Prop("string", "要写入的完整文件内容。"),
                    ["explanation"] = Prop("string", "本次写入的简短中文说明。")
                }, "path", "content"),
                MakeTool("get_errors", "读取当前 Visual Studio 错误列表中的编译错误与警告。", new JObject
                {
                    ["include_warnings"] = Prop("boolean", "是否包含警告和消息，默认 true。"),
                    ["max_results"] = Prop("integer", "最大返回条数，默认 40。")
                }),
                MakeTool("git_status", "只读查看当前工作区的 git status --short --branch。", new JObject()),
                MakeTool("git_diff", "只读查看当前工作区的 git diff（支持暂存区或指定路径）。", new JObject
                {
                    ["staged"] = Prop("boolean", "是否查看已暂存变更 (git diff --cached)，默认 false。"),
                    ["path"] = Prop("string", "可选：相对路径筛选。")
                }),
                MakeTool("open_file", "在 Visual Studio 编辑器中打开指定工作区文件，并可跳转到指定行。", new JObject
                {
                    ["path"] = Prop("string", "相对解决方案根目录的文件路径。"),
                    ["line"] = Prop("integer", "可选：要定位的行号（从 1 开始）。")
                }, "path")
            };
        }

        public async Task<string> ExecuteAsync(ToolCallInfo toolCall)
        {
            if (toolCall == null)
            {
                return ErrorJson("Empty tool call.");
            }

            if (string.IsNullOrWhiteSpace(_solutionRoot) || !Directory.Exists(_solutionRoot))
            {
                return ErrorJson("当前未打开解决方案或有效工作目录，无法执行工作区工具。");
            }

            JObject args;
            try
            {
                args = string.IsNullOrWhiteSpace(toolCall.Arguments) ? new JObject() : JObject.Parse(toolCall.Arguments);
            }
            catch (Exception ex)
            {
                return ErrorJson("工具参数 JSON 解析失败: " + ex.Message);
            }

            try
            {
                switch (toolCall.Name)
                {
                    case "list_files":
                        return ExecuteListFiles(args);

                    case "read_file":
                        return await ExecuteReadFileAsync(args).ConfigureAwait(false);

                    case "search_text":
                        return ExecuteSearchText(args);

                    case "edit_file":
                        return await ExecuteEditFileAsync(args).ConfigureAwait(false);

                    case "write_file":
                        return await ExecuteWriteFileAsync(args).ConfigureAwait(false);

                    case "get_errors":
                        return await ExecuteGetErrorsAsync(args).ConfigureAwait(false);

                    case "git_status":
                        return await ExecuteGitStatusAsync().ConfigureAwait(false);

                    case "git_diff":
                        return await ExecuteGitDiffAsync(args).ConfigureAwait(false);

                    case "open_file":
                        return await ExecuteOpenFileAsync(args).ConfigureAwait(false);

                    default:
                        return ErrorJson("未知工具: " + toolCall.Name);
                }
            }
            catch (Exception ex)
            {
                return ErrorJson(ex.Message);
            }
        }

        private string ExecuteListFiles(JObject args)
        {
            string subDir = (string)args["sub_dir"] ?? string.Empty;
            int maxResults = args["max_results"] == null ? 150 : Math.Max(1, Math.Min(500, args["max_results"].Value<int>()));
            string targetDir = string.IsNullOrWhiteSpace(subDir) ? _solutionRoot : ResolveSafePath(subDir);
            if (!Directory.Exists(targetDir))
            {
                return ErrorJson("目录不存在: " + subDir);
            }

            var files = new List<string>();
            CollectFiles(targetDir, files, maxResults);

            var arr = new JArray();
            foreach (string f in files)
            {
                arr.Add(EditorService.GetRelativePath(_solutionRoot, f));
            }

            return new JObject
            {
                ["ok"] = true,
                ["count"] = arr.Count,
                ["files"] = arr
            }.ToString(Formatting.None);
        }

        private async Task<string> ExecuteReadFileAsync(JObject args)
        {
            string relPath = (string)args["path"] ?? string.Empty;
            string fullPath = ResolveSafePath(relPath);
            if (!File.Exists(fullPath))
            {
                return ErrorJson("文件不存在: " + relPath);
            }

            string text = await EditorService.ReadOpenBufferTextAsync(fullPath).ConfigureAwait(false);
            if (text == null)
            {
                text = File.ReadAllText(fullPath, Encoding.UTF8);
            }

            string[] lines = text.Replace("\r\n", "\n").Split('\n');
            int startLine = args["start_line"] == null ? 1 : Math.Max(1, args["start_line"].Value<int>());
            int endLine = args["end_line"] == null ? lines.Length : Math.Min(lines.Length, args["end_line"].Value<int>());

            if (startLine > lines.Length)
            {
                return ErrorJson("start_line 超出文件行数 (" + lines.Length + ")。");
            }

            var sb = new StringBuilder();
            int emitted = 0;
            for (int i = startLine - 1; i < endLine && i < lines.Length; i++)
            {
                sb.Append(i + 1).Append(": ").AppendLine(lines[i]);
                emitted++;
                if (sb.Length > 24000)
                {
                    sb.AppendLine("... (内容已截断，请指定 start_line/end_line 分段读取)");
                    break;
                }
            }

            return new JObject
            {
                ["ok"] = true,
                ["path"] = EditorService.GetRelativePath(_solutionRoot, fullPath),
                ["total_lines"] = lines.Length,
                ["returned_lines"] = emitted,
                ["content"] = sb.ToString()
            }.ToString(Formatting.None);
        }

        private string ExecuteSearchText(JObject args)
        {
            string query = (string)args["query"] ?? string.Empty;
            if (string.IsNullOrEmpty(query))
            {
                return ErrorJson("query 不能为空。");
            }

            int maxResults = args["max_results"] == null ? 40 : Math.Max(1, Math.Min(200, args["max_results"].Value<int>()));
            var files = new List<string>();
            CollectFiles(_solutionRoot, files, 600);

            var matches = new JArray();
            foreach (string file in files)
            {
                if (matches.Count >= maxResults)
                {
                    break;
                }

                string ext = Path.GetExtension(file);
                if (BinaryExtensions.Contains(ext))
                {
                    continue;
                }

                try
                {
                    var fi = new FileInfo(file);
                    if (fi.Length > 512 * 1024)
                    {
                        continue;
                    }

                    string[] lines = File.ReadAllLines(file, Encoding.UTF8);
                    string rel = EditorService.GetRelativePath(_solutionRoot, file);
                    for (int i = 0; i < lines.Length; i++)
                    {
                        if (lines[i].IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            matches.Add(new JObject
                            {
                                ["path"] = rel,
                                ["line"] = i + 1,
                                ["text"] = lines[i].Length > 200 ? lines[i].Substring(0, 200) + "..." : lines[i]
                            });
                            if (matches.Count >= maxResults)
                            {
                                break;
                            }
                        }
                    }
                }
                catch
                {
                    // Skip unreadable files.
                }
            }

            return new JObject
            {
                ["ok"] = true,
                ["count"] = matches.Count,
                ["matches"] = matches
            }.ToString(Formatting.None);
        }

        private async Task<string> ExecuteEditFileAsync(JObject args)
        {
            string relPath = (string)args["path"] ?? string.Empty;
            string oldText = (string)args["old_text"] ?? string.Empty;
            string newText = (string)args["new_text"] ?? string.Empty;
            string explanation = (string)args["explanation"] ?? "修改代码";

            if (string.IsNullOrEmpty(oldText))
            {
                return ErrorJson("old_text 不能为空。");
            }

            string fullPath = ResolveSafePath(relPath);
            if (!File.Exists(fullPath))
            {
                return ErrorJson("文件不存在: " + relPath);
            }

            string original = await EditorService.ReadOpenBufferTextAsync(fullPath).ConfigureAwait(false);
            if (original == null)
            {
                original = File.ReadAllText(fullPath, Encoding.UTF8);
            }

            int idx = original.IndexOf(oldText, StringComparison.Ordinal);
            string normalizedOld = oldText;
            if (idx < 0)
            {
                // Retry after aligning line endings to the file's newline style.
                string targetNl = original.IndexOf("\r\n", StringComparison.Ordinal) >= 0 ? "\r\n" : "\n";
                normalizedOld = oldText.Replace("\r\n", "\n").Replace("\n", targetNl);
                idx = original.IndexOf(normalizedOld, StringComparison.Ordinal);
                if (idx >= 0)
                {
                    newText = newText.Replace("\r\n", "\n").Replace("\n", targetNl);
                }
            }

            if (idx < 0)
            {
                return ErrorJson("未在文件中找到匹配的 old_text，请先调用 read_file 核对精确内容。");
            }

            string proposed = original.Substring(0, idx) + newText + original.Substring(idx + normalizedOld.Length);
            var edit = new PendingFileEdit
            {
                Id = Guid.NewGuid().ToString("N"),
                RelativePath = EditorService.GetRelativePath(_solutionRoot, fullPath),
                FullPath = fullPath,
                OriginalContent = original,
                ProposedContent = proposed,
                Explanation = explanation,
                IsNewFile = false
            };

            if (_autoApply)
            {
                bool applied = await EditorService.ApplyFileEditAsync(edit).ConfigureAwait(false);
                _onPendingEdit?.Invoke(edit);
                return new JObject
                {
                    ["ok"] = applied,
                    ["status"] = applied ? "applied" : "failed",
                    ["path"] = edit.RelativePath
                }.ToString(Formatting.None);
            }

            _onPendingEdit?.Invoke(edit);
            return new JObject
            {
                ["ok"] = true,
                ["status"] = "pending_user_approval",
                ["path"] = edit.RelativePath,
                ["message"] = "已生成 Diff 预览卡片，等待用户在界面点击“应用修改”。"
            }.ToString(Formatting.None);
        }

        private async Task<string> ExecuteWriteFileAsync(JObject args)
        {
            string relPath = (string)args["path"] ?? string.Empty;
            string content = (string)args["content"] ?? string.Empty;
            string explanation = (string)args["explanation"] ?? "写入文件";

            string fullPath = ResolveSafePath(relPath);
            bool exists = File.Exists(fullPath);
            string original = string.Empty;
            if (exists)
            {
                original = await EditorService.ReadOpenBufferTextAsync(fullPath).ConfigureAwait(false);
                if (original == null)
                {
                    original = File.ReadAllText(fullPath, Encoding.UTF8);
                }
            }

            var edit = new PendingFileEdit
            {
                Id = Guid.NewGuid().ToString("N"),
                RelativePath = EditorService.GetRelativePath(_solutionRoot, fullPath),
                FullPath = fullPath,
                OriginalContent = original,
                ProposedContent = content,
                Explanation = explanation,
                IsNewFile = !exists
            };

            if (_autoApply)
            {
                bool applied = await EditorService.ApplyFileEditAsync(edit).ConfigureAwait(false);
                _onPendingEdit?.Invoke(edit);
                return new JObject
                {
                    ["ok"] = applied,
                    ["status"] = applied ? "applied" : "failed",
                    ["path"] = edit.RelativePath
                }.ToString(Formatting.None);
            }

            _onPendingEdit?.Invoke(edit);
            return new JObject
            {
                ["ok"] = true,
                ["status"] = "pending_user_approval",
                ["path"] = edit.RelativePath,
                ["message"] = "已生成文件变更 Diff 卡片，等待用户在界面确认。"
            }.ToString(Formatting.None);
        }

        private async Task<string> ExecuteGetErrorsAsync(JObject args)
        {
            bool includeWarnings = args["include_warnings"] == null || args["include_warnings"].Value<bool>();
            int maxResults = args["max_results"] == null ? 40 : Math.Max(1, Math.Min(150, args["max_results"].Value<int>()));
            List<VsErrorItemInfo> items = await EditorService.GetErrorListItemsAsync(maxResults, includeWarnings).ConfigureAwait(false);

            var arr = new JArray();
            for (int i = 0; i < items.Count; i++)
            {
                VsErrorItemInfo item = items[i];
                arr.Add(new JObject
                {
                    ["severity"] = item.Severity,
                    ["project"] = item.Project,
                    ["path"] = item.RelativePath,
                    ["line"] = item.Line,
                    ["column"] = item.Column,
                    ["description"] = item.Description
                });
            }

            return new JObject
            {
                ["ok"] = true,
                ["count"] = arr.Count,
                ["items"] = arr
            }.ToString(Formatting.None);
        }

        private async Task<string> ExecuteGitStatusAsync()
        {
            GitCommandResult result = await GitService.GetStatusAsync(_solutionRoot).ConfigureAwait(false);
            if (!result.Ok)
            {
                return ErrorJson(string.IsNullOrWhiteSpace(result.Error) ? "git status 执行失败。" : result.Error.Trim());
            }

            return new JObject
            {
                ["ok"] = true,
                ["status"] = result.Output.TrimEnd()
            }.ToString(Formatting.None);
        }

        private async Task<string> ExecuteGitDiffAsync(JObject args)
        {
            bool staged = args["staged"] != null && args["staged"].Value<bool>();
            string pathFilter = (string)args["path"] ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(pathFilter))
            {
                // Validate that path stays inside workspace root.
                string resolved = ResolveSafePath(pathFilter);
                pathFilter = EditorService.GetRelativePath(_solutionRoot, resolved).Replace('\\', '/');
            }

            GitCommandResult result = await GitService.GetDiffAsync(_solutionRoot, staged, pathFilter, 16000).ConfigureAwait(false);
            if (!result.Ok)
            {
                return ErrorJson(string.IsNullOrWhiteSpace(result.Error) ? "git diff 执行失败。" : result.Error.Trim());
            }

            return new JObject
            {
                ["ok"] = true,
                ["staged"] = staged,
                ["diff"] = result.Output.TrimEnd()
            }.ToString(Formatting.None);
        }

        private async Task<string> ExecuteOpenFileAsync(JObject args)
        {
            string relPath = (string)args["path"] ?? string.Empty;
            int line = args["line"] == null ? 0 : Math.Max(0, args["line"].Value<int>());
            string fullPath = ResolveSafePath(relPath);
            if (!File.Exists(fullPath))
            {
                return ErrorJson("文件不存在: " + relPath);
            }

            bool ok = await EditorService.OpenFileAtLineAsync(fullPath, line).ConfigureAwait(false);
            return new JObject
            {
                ["ok"] = ok,
                ["path"] = EditorService.GetRelativePath(_solutionRoot, fullPath),
                ["line"] = line
            }.ToString(Formatting.None);
        }

        private void CollectFiles(string dir, List<string> output, int maxResults)
        {
            if (output.Count >= maxResults)
            {
                return;
            }

            try
            {
                foreach (string file in Directory.GetFiles(dir))
                {
                    output.Add(file);
                    if (output.Count >= maxResults)
                    {
                        return;
                    }
                }

                foreach (string sub in Directory.GetDirectories(dir))
                {
                    string name = Path.GetFileName(sub);
                    if (IgnoredDirs.Contains(name))
                    {
                        continue;
                    }
                    CollectFiles(sub, output, maxResults);
                    if (output.Count >= maxResults)
                    {
                        return;
                    }
                }
            }
            catch
            {
                // Skip inaccessible folders.
            }
        }

        private string ResolveSafePath(string inputPath)
        {
            if (string.IsNullOrWhiteSpace(inputPath))
            {
                throw new InvalidOperationException("路径不能为空。");
            }

            string rootFull = Path.GetFullPath(_solutionRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            string combined = Path.IsPathRooted(inputPath)
                ? Path.GetFullPath(inputPath)
                : Path.GetFullPath(Path.Combine(_solutionRoot, inputPath));

            if (!combined.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(combined + Path.DirectorySeparatorChar, rootFull, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("安全限制：禁止访问工作区目录之外的路径 (" + inputPath + ")。");
            }

            return combined;
        }

        private static JObject MakeTool(string name, string description, JObject properties, params string[] required)
        {
            var parameters = new JObject
            {
                ["type"] = "object",
                ["properties"] = properties
            };
            if (required != null && required.Length > 0)
            {
                parameters["required"] = new JArray(required);
            }

            return new JObject
            {
                ["type"] = "function",
                ["function"] = new JObject
                {
                    ["name"] = name,
                    ["description"] = description,
                    ["parameters"] = parameters
                }
            };
        }

        private static JObject Prop(string type, string description)
        {
            return new JObject
            {
                ["type"] = type,
                ["description"] = description
            };
        }

        private static string ErrorJson(string message)
        {
            return new JObject
            {
                ["ok"] = false,
                ["error"] = message ?? "Unknown error"
            }.ToString(Formatting.None);
        }
    }
}
