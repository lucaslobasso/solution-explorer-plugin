using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Explorer.Core.Git
{
    public sealed class GitResult
    {
        public int ExitCode { get; set; }
        public string Output { get; set; } = "";
        public string Error { get; set; } = "";
        public bool Ok => ExitCode == 0;
    }

    /// <summary>Runs the user's installed git (spec section 9: nothing bundled, so the install stays small).</summary>
    public sealed class GitRunner
    {
        private readonly string _gitPath;

        public GitRunner(string gitPath) => _gitPath = gitPath;

        /// <summary>The first git.exe found on PATH or in the usual install folders; null when git is not installed.</summary>
        public static string? Locate(IEnumerable<string>? extraDirectories = null)
        {
            var candidates = new List<string>();
            var path = Environment.GetEnvironmentVariable("PATH") ?? "";
            candidates.AddRange(path.Split(Path.PathSeparator).Where(p => p.Length > 0).Select(p => Path.Combine(p.Trim('"'), "git.exe")));
            foreach (var pf in new[] { Environment.GetEnvironmentVariable("ProgramFiles"), Environment.GetEnvironmentVariable("ProgramFiles(x86)") })
                if (!string.IsNullOrEmpty(pf)) candidates.Add(Path.Combine(pf!, "Git", "cmd", "git.exe"));
            if (extraDirectories != null) candidates.AddRange(extraDirectories.Select(d => Path.Combine(d, "git.exe")));
            return candidates.FirstOrDefault(File.Exists);
        }

        /// <summary>
        /// Runs git in a repository and returns everything it printed, exactly as written (NUL separators from -z kept).
        /// "--no-optional-locks" keeps us from fighting Visual Studio's own git for the index lock.
        /// </summary>
        public GitResult Run(string workingDirectory, params string[] args) => Run(workingDirectory, 30000, args);

        public GitResult Run(string workingDirectory, int timeoutMs, params string[] args)
        {
            var psi = new ProcessStartInfo(_gitPath)
            {
                WorkingDirectory = workingDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = new UTF8Encoding(false),
                StandardErrorEncoding = new UTF8Encoding(false),
                Arguments = "--no-optional-locks " + string.Join(" ", args.Select(Quote)),
            };
            psi.EnvironmentVariables["GIT_TERMINAL_PROMPT"] = "0";

            Process? p;
            try { p = Process.Start(psi); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException)
            {
                return new GitResult { ExitCode = -1, Error = ex.Message };
            }
            if (p == null) return new GitResult { ExitCode = -1, Error = "git did not start" };

            using (p)
            {
                // Read both streams at the same time so a full pipe can never block git.
                var errTask = Task.Run(() => p.StandardError.ReadToEnd());
                var outTask = Task.Run(() => p.StandardOutput.ReadToEnd());
                if (!p.WaitForExit(timeoutMs))
                {
                    try { p.Kill(); } catch { }
                    return new GitResult { ExitCode = -2, Error = "git timed out" };
                }
                return new GitResult { ExitCode = p.ExitCode, Output = outTask.Result, Error = errTask.Result };
            }
        }

        private static string Quote(string arg)
        {
            if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return arg;
            return "\"" + arg.Replace("\"", "\\\"") + "\"";
        }
    }
}
