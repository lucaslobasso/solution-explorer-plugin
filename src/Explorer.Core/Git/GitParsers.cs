using System;
using System.Collections.Generic;
using System.Linq;

namespace Explorer.Core.Git
{
    public enum GitChangeKind { Modified, Added, Deleted, Renamed, Untracked, Conflicted }

    public sealed class GitChangedFile
    {
        public GitChangedFile(string relativePath, GitChangeKind kind, bool staged, string? oldPath = null)
        {
            RelativePath = relativePath; Kind = kind; Staged = staged; OldPath = oldPath;
        }
        /// <summary>Path from the repository root, forward slashes.</summary>
        public string RelativePath { get; }
        public GitChangeKind Kind { get; }
        public bool Staged { get; }
        public string? OldPath { get; }
        /// <summary>A directory that is entirely untracked (git reports it as one entry ending in a slash).</summary>
        public bool IsUntrackedDirectory => Kind == GitChangeKind.Untracked && RelativePath.EndsWith("/");

        public string Letter
        {
            get
            {
                switch (Kind)
                {
                    case GitChangeKind.Modified: return "M";
                    case GitChangeKind.Added: return "A";
                    case GitChangeKind.Deleted: return "D";
                    case GitChangeKind.Renamed: return "R";
                    case GitChangeKind.Untracked: return "?";
                    default: return "!";
                }
            }
        }
    }

    public sealed class GitStatus
    {
        public string? Branch { get; set; }
        public bool Detached { get; set; }
        public string? HeadSha { get; set; }
        public int Ahead { get; set; }
        public int Behind { get; set; }
        public List<GitChangedFile> Files { get; } = new List<GitChangedFile>();
    }

    /// <summary>Parsers for git's machine-readable output. Pure functions, tested on recorded output.</summary>
    public static class GitParsers
    {
        /// <summary>"git status --porcelain=v2 --branch -z" (NUL-separated).</summary>
        public static GitStatus ParseStatus(string output)
        {
            var status = new GitStatus();
            var tokens = output.Split('\0');
            for (var i = 0; i < tokens.Length; i++)
            {
                var t = tokens[i];
                if (t.Length == 0) continue;

                if (t.StartsWith("# branch.head "))
                {
                    var head = t.Substring("# branch.head ".Length);
                    status.Detached = head == "(detached)";
                    status.Branch = status.Detached ? null : head;
                }
                else if (t.StartsWith("# branch.oid ")) { var oid = t.Substring("# branch.oid ".Length); status.HeadSha = oid == "(initial)" ? null : oid; }
                else if (t.StartsWith("# branch.ab "))
                {
                    var parts = t.Substring("# branch.ab ".Length).Split(' ');
                    if (parts.Length == 2) { int.TryParse(parts[0].TrimStart('+'), out var a); int.TryParse(parts[1].TrimStart('-'), out var b); status.Ahead = a; status.Behind = b; }
                }
                else if (t[0] == '1' && t.Length > 2 && t[1] == ' ')
                {
                    var f = t.Split(new[] { ' ' }, 9);
                    if (f.Length == 9) status.Files.Add(FromXY(f[1], f[8]));
                }
                else if (t[0] == '2' && t.Length > 2 && t[1] == ' ')
                {
                    var f = t.Split(new[] { ' ' }, 10);
                    var oldPath = i + 1 < tokens.Length ? tokens[++i] : null; // the original path follows as its own token
                    if (f.Length == 10) status.Files.Add(new GitChangedFile(f[9], GitChangeKind.Renamed, f[1][0] != '.', oldPath));
                }
                else if (t[0] == 'u' && t.Length > 2 && t[1] == ' ')
                {
                    var f = t.Split(new[] { ' ' }, 11);
                    if (f.Length == 11) status.Files.Add(new GitChangedFile(f[10], GitChangeKind.Conflicted, false));
                }
                else if (t[0] == '?' && t.Length > 2 && t[1] == ' ')
                {
                    status.Files.Add(new GitChangedFile(t.Substring(2), GitChangeKind.Untracked, false));
                }
                // "!" lines (ignored files) are never requested.
            }
            return status;
        }

        private static GitChangedFile FromXY(string xy, string path)
        {
            var x = xy[0]; var y = xy[1];
            var staged = x != '.';
            GitChangeKind kind;
            if (x == 'D' || y == 'D') kind = GitChangeKind.Deleted;
            else if (x == 'A') kind = GitChangeKind.Added;
            else if (x == 'R' || x == 'C') kind = GitChangeKind.Renamed;
            else kind = GitChangeKind.Modified;
            return new GitChangedFile(path, kind, staged);
        }

        /// <summary>"git diff --name-status -z -M &lt;rev&gt;" (NUL-separated: status, path[, new path for renames and copies]).</summary>
        public static List<GitChangedFile> ParseNameStatus(string output)
        {
            var result = new List<GitChangedFile>();
            var tokens = output.Split('\0');
            for (var i = 0; i < tokens.Length; i++)
            {
                var code = tokens[i];
                if (code.Length == 0) continue;
                var letter = code[0];
                if ((letter == 'R' || letter == 'C') && i + 2 < tokens.Length)
                {
                    result.Add(new GitChangedFile(tokens[i + 2], GitChangeKind.Renamed, false, tokens[i + 1]));
                    i += 2;
                }
                else if (i + 1 < tokens.Length)
                {
                    var path = tokens[++i];
                    GitChangeKind kind = letter == 'A' ? GitChangeKind.Added : letter == 'D' ? GitChangeKind.Deleted
                        : letter == 'U' ? GitChangeKind.Conflicted : GitChangeKind.Modified;
                    result.Add(new GitChangedFile(path, kind, false));
                }
            }
            return result;
        }
    }
}
