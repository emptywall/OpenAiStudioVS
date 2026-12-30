using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace OpenAiStudioVS.Services
{
    internal sealed class GitCommandResult
    {
        public bool Ok { get; set; }
        public string Output { get; set; } = string.Empty;
        public string Error { get; set; } = string.Empty;
    }

    internal static class GitService
    {
        public static Task<GitCommandResult> GetStatusAsync(string solutionRoot)
        {
            return RunGitAsync(solutionRoot, "status --short --branch", 8000);
        }

        public static async Task<GitCommandResult> GetDiffAsync(string solutionRoot, bool stagedOnly, string pathFilter, int maxChars = 16000)
        {
            var args = new StringBuilder(stagedOnly ? "diff --cached" : "diff");
            string safePath = SanitizePathFilter(pathFilter);
            if (!string.IsNullOrEmpty(safePath))
            {
                args.Append(" -- \"").Append(safePath).Append('"');
            }

            GitCommandResult result = await RunGitAsync(solutionRoot, args.ToString(), 10000).ConfigureAwait(false);
            if (result.Ok && result.Output != null && result.Output.Length > maxChars)
            {
                result.Output = result.Output.Substring(0, maxChars) + "\n... (diff 过长已截断)";
            }
            return result;
        }

        public static Task<GitCommandResult> GetRecentLogAsync(string solutionRoot, int count = 10)
        {
            int clamped = Math.Max(1, Math.Min(30, count));
            return RunGitAsync(solutionRoot, "log -n " + clamped + " --oneline", 8000);
        }

        public static async Task<string> BuildGitContextSummaryAsync(string solutionRoot, int maxDiffChars = 14000)
        {
            if (string.IsNullOrWhiteSpace(solutionRoot) || !Directory.Exists(solutionRoot))
            {
                return string.Empty;
            }

            GitCommandResult status = await GetStatusAsync(solutionRoot).ConfigureAwait(false);
            if (!status.Ok)
            {
                string msg = string.IsNullOrWhiteSpace(status.Error) ? "无法执行 git 命令（可能未安装 git 或当前目录不是 git 仓库）。" : status.Error.Trim();
                return "Git 状态读取失败：" + msg + "\n";
            }

            GitCommandResult stagedDiff = await GetDiffAsync(solutionRoot, true, string.Empty, maxDiffChars).ConfigureAwait(false);
            bool hasStaged = stagedDiff.Ok && !string.IsNullOrWhiteSpace(stagedDiff.Output);
            GitCommandResult diffToUse = hasStaged
                ? stagedDiff
                : await GetDiffAsync(solutionRoot, false, string.Empty, maxDiffChars).ConfigureAwait(false);
            GitCommandResult log = await GetRecentLogAsync(solutionRoot, 5).ConfigureAwait(false);

            var sb = new StringBuilder();
            sb.AppendLine("当前 Git 状态（git status --short --branch）：");
            sb.AppendLine("```");
            sb.AppendLine(string.IsNullOrWhiteSpace(status.Output) ? "(工作区干净，无变更)" : status.Output.TrimEnd());
            sb.AppendLine("```");
            sb.AppendLine();

            if (diffToUse.Ok && !string.IsNullOrWhiteSpace(diffToUse.Output))
            {
                sb.AppendLine(hasStaged ? "已暂存变更（git diff --cached）：" : "未暂存变更（git diff）：");
                sb.AppendLine("```diff");
                sb.AppendLine(diffToUse.Output.TrimEnd());
                sb.AppendLine("```");
                sb.AppendLine();
            }

            if (log.Ok && !string.IsNullOrWhiteSpace(log.Output))
            {
                sb.AppendLine("最近 5 次提交（git log --oneline）：");
                sb.AppendLine("```");
                sb.AppendLine(log.Output.TrimEnd());
                sb.AppendLine("```");
                sb.AppendLine();
            }

            return sb.ToString();
        }

        private static string SanitizePathFilter(string pathFilter)
        {
            if (string.IsNullOrWhiteSpace(pathFilter))
            {
                return string.Empty;
            }

            string trimmed = pathFilter.Trim().Replace('"', ' ');
            if (trimmed.StartsWith("-", StringComparison.Ordinal))
            {
                return string.Empty;
            }
            if (trimmed.IndexOf('\r') >= 0 || trimmed.IndexOf('\n') >= 0 || trimmed.IndexOf('\0') >= 0)
            {
                return string.Empty;
            }
            return trimmed;
        }

        private static Task<GitCommandResult> RunGitAsync(string workingDir, string arguments, int timeoutMs)
        {
            return Task.Run(() =>
            {
                if (string.IsNullOrWhiteSpace(workingDir) || !Directory.Exists(workingDir))
                {
                    return new GitCommandResult { Ok = false, Error = "工作目录不存在。" };
                }

                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = "git",
                        Arguments = arguments,
                        WorkingDirectory = workingDir,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        StandardOutputEncoding = Encoding.UTF8,
                        StandardErrorEncoding = Encoding.UTF8
                    };

                    using (var process = new Process { StartInfo = psi })
                    {
                        var stdout = new StringBuilder();
                        var stderr = new StringBuilder();

                        process.OutputDataReceived += (s, e) =>
                        {
                            if (e.Data != null)
                            {
                                lock (stdout) { stdout.AppendLine(e.Data); }
                            }
                        };
                        process.ErrorDataReceived += (s, e) =>
                        {
                            if (e.Data != null)
                            {
                                lock (stderr) { stderr.AppendLine(e.Data); }
                            }
                        };

                        if (!process.Start())
                        {
                            return new GitCommandResult { Ok = false, Error = "无法启动 git 进程。" };
                        }

                        process.BeginOutputReadLine();
                        process.BeginErrorReadLine();

                        bool exited = process.WaitForExit(Math.Max(1000, timeoutMs));
                        if (!exited)
                        {
                            try { process.Kill(); } catch { }
                            try { process.CancelOutputRead(); } catch { }
                            try { process.CancelErrorRead(); } catch { }
                            try { process.WaitForExit(1000); } catch { }
                            return new GitCommandResult { Ok = false, Error = "git 命令执行超时。" };
                        }

                        // Ensure async output handlers finish flushing.
                        process.WaitForExit();

                        string outText;
                        string errText;
                        lock (stdout) { outText = stdout.ToString(); }
                        lock (stderr) { errText = stderr.ToString(); }

                        return new GitCommandResult
                        {
                            Ok = process.ExitCode == 0,
                            Output = outText,
                            Error = errText
                        };
                    }
                }
                catch (Exception ex)
                {
                    return new GitCommandResult
                    {
                        Ok = false,
                        Error = ex.Message
                    };
                }
            });
        }
    }
}
