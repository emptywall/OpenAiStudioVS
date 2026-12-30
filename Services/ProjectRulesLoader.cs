using System;
using System.IO;
using System.Text;

namespace OpenAiStudioVS.Services
{
    internal sealed class ProjectRulesResult
    {
        public string FilePath { get; set; } = string.Empty;
        public string RelativePath { get; set; } = string.Empty;
        public string Content { get; set; } = string.Empty;
    }

    internal static class ProjectRulesLoader
    {
        private static readonly string[] CandidateRelativePaths = new[]
        {
            ".openaistudio.md",
            "AGENTS.md",
            "CLAUDE.md",
            ".cursorrules",
            @".github\copilot-instructions.md"
        };

        public static ProjectRulesResult Load(string solutionRoot, int maxChars = 8000)
        {
            if (string.IsNullOrWhiteSpace(solutionRoot) || !Directory.Exists(solutionRoot))
            {
                return null;
            }

            for (int i = 0; i < CandidateRelativePaths.Length; i++)
            {
                string rel = CandidateRelativePaths[i];
                try
                {
                    string candidate = Path.Combine(solutionRoot, rel);
                    if (!File.Exists(candidate))
                    {
                        continue;
                    }

                    string text = File.ReadAllText(candidate, Encoding.UTF8);
                    if (string.IsNullOrWhiteSpace(text))
                    {
                        continue;
                    }

                    if (maxChars > 0 && text.Length > maxChars)
                    {
                        text = text.Substring(0, maxChars) + "\n... (项目规则过长已截断)";
                    }

                    return new ProjectRulesResult
                    {
                        FilePath = candidate,
                        RelativePath = rel.Replace('\\', '/'),
                        Content = text.Trim()
                    };
                }
                catch
                {
                    // Skip unreadable rule file candidate.
                }
            }

            return null;
        }
    }
}
