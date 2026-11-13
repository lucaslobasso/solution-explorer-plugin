using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Explorer.Core.Git
{
    /// <summary>The last known state of one repository.</summary>
    public sealed class RepoState
    {
        public RepoState(GitStatus status, string root)
        {
            Status = status;
            var byPath = new Dictionary<string, GitChangedFile>(StringComparer.OrdinalIgnoreCase);
            var untrackedDirs = new List<string>();
            var dirty = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in status.Files)
            {
                var full = Path.Combine(root, f.RelativePath.TrimEnd('/').Replace('/', '\\'));
                if (f.IsUntrackedDirectory) untrackedDirs.Add(full.TrimEnd('\\') + "\\");
                else byPath[full] = f;
                for (var d = Path.GetDirectoryName(full); !string.IsNullOrEmpty(d) && d.Length >= root.Length; d = Path.GetDirectoryName(d))
                    if (!dirty.Add(d)) break;
            }
            ByFullPath = byPath; UntrackedDirectories = untrackedDirs; DirtyDirectories = dirty;
        }

        public GitStatus Status { get; }
        public IReadOnlyDictionary<string, GitChangedFile> ByFullPath { get; }
        public IReadOnlyList<string> UntrackedDirectories { get; }
        public ISet<string> DirtyDirectories { get; }
    }

    public sealed class GitRepository
    {
        internal GitRepository(string root) => Root = root;
        public string Root { get; }
        public string Name => Path.GetFileName(Root.TrimEnd('\\'));
        public RepoState? State { get; internal set; }
        public string Branch => State?.Status.Branch ?? (State?.Status.Detached == true ? "(detached HEAD)" : "(no commits yet)");
        /// <summary>Changes whenever a refresh found something different; used to cache comparisons.</summary>
        public int Version { get; internal set; }
        internal int Refreshing;
        internal int RefreshQueued;
        internal FileSystemWatcher? Watcher;
        internal Timer? Debounce;
        internal BranchComparison? CachedComparison;
        internal int CachedComparisonVersion = -1;
    }

    public sealed class BranchComparison
    {
        public string? BaseRef { get; set; }
        public string? MergeBase { get; set; }
        public string? Error { get; set; }
        public List<GitChangedFile> Files { get; } = new List<GitChangedFile>();
    }

    /// <summary>
    /// Everything git for a solution that may span several repositories: finding them, keeping their status current
    /// in the background (debounced, one run per repo, using the installed git), guessing a base branch, comparing
    /// a branch with it. Information only: nothing here changes a repository.
    /// </summary>
    public sealed class GitService : IDisposable
    {
        private static readonly string[] BaseCandidates = { "origin/main", "origin/master", "origin/develop", "main", "master", "develop" };

        private readonly GitRunner _git;
        private readonly HashSet<string> _noise;
        private readonly Func<string, string?> _baseOverride;
        private readonly List<GitRepository> _repos = new List<GitRepository>();
        private int _disposed;
        private readonly int _debounceMs;

        public GitService(GitRunner git, IEnumerable<string> projectDirectories, IEnumerable<string> noise,
            Func<string, string?>? baseOverride = null, int debounceMs = 700)
        {
            _git = git;
            _noise = new HashSet<string>(noise, StringComparer.OrdinalIgnoreCase);
            _baseOverride = baseOverride ?? (_ => null);
            _debounceMs = debounceMs;
            foreach (var root in FindRepositoryRoots(projectDirectories)) _repos.Add(new GitRepository(root));
        }

        public IReadOnlyList<GitRepository> Repositories => _repos;

        /// <summary>Raised on a background thread when any repository's status changed.</summary>
        public event Action? Changed;

        /// <summary>Starts watching and runs the first status for every repository (in the background).</summary>
        public void Start()
        {
            foreach (var repo in _repos)
            {
                StartWatching(repo);
                Task.Run(() => Refresh(repo));
            }
        }

        /// <summary>Walk up from each folder to the first one that has .git (a folder, or a file for worktrees and submodules).</summary>
        public static IReadOnlyList<string> FindRepositoryRoots(IEnumerable<string> directories)
        {
            var roots = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var start in directories)
            {
                for (var d = start.TrimEnd('\\'); !string.IsNullOrEmpty(d); d = Path.GetDirectoryName(d))
                {
                    if (Directory.Exists(Path.Combine(d, ".git")) || File.Exists(Path.Combine(d, ".git")))
                    {
                        if (seen.Add(d)) roots.Add(d);
                        break;
                    }
                }
            }
            return roots;
        }

        public GitRepository? RepositoryFor(string fullPath)
        {
            GitRepository? best = null;
            foreach (var r in _repos)
            {
                if ((fullPath.TrimEnd('\\') + "\\").StartsWith(r.Root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)
                    && (best == null || r.Root.Length > best.Root.Length)) best = r;
            }
            return best;
        }

        // ---- badges ----------------------------------------------------------------------------

        /// <summary>M, A, D, R, ? or ! for a changed file; a dot for a folder that contains changes; null when clean.</summary>
        public string? BadgeFor(string fullPath, bool isDirectory)
        {
            var repo = RepositoryFor(fullPath);
            var state = repo?.State;
            if (state == null) return null;

            if (isDirectory)
            {
                var dir = fullPath.TrimEnd('\\');
                if (state.DirtyDirectories.Contains(dir)) return "•";
                return IsInsideUntracked(state, dir + "\\") ? "?" : null;
            }
            if (state.ByFullPath.TryGetValue(fullPath, out var change)) return change.Letter;
            return IsInsideUntracked(state, fullPath) ? "?" : null;
        }

        private static bool IsInsideUntracked(RepoState state, string path)
        {
            foreach (var d in state.UntrackedDirectories)
                if (path.StartsWith(d, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        // ---- refreshing ------------------------------------------------------------------------

        public void RefreshAll()
        {
            foreach (var r in _repos) Refresh(r);
        }

        /// <summary>Runs "git status" for one repo. Overlapping requests collapse into one follow-up run.</summary>
        public void Refresh(GitRepository repo)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            if (Interlocked.Exchange(ref repo.Refreshing, 1) == 1) { Volatile.Write(ref repo.RefreshQueued, 1); return; }
            try
            {
                do
                {
                    Volatile.Write(ref repo.RefreshQueued, 0);
                    var result = _git.Run(repo.Root, "status", "--porcelain=v2", "--branch", "-z");
                    if (result.Ok)
                    {
                        var state = new RepoState(GitParsers.ParseStatus(result.Output), repo.Root);
                        repo.State = state;
                        repo.Version++;
                        Changed?.Invoke();
                    }
                } while (Volatile.Read(ref repo.RefreshQueued) == 1 && Volatile.Read(ref _disposed) == 0);
            }
            finally { Volatile.Write(ref repo.Refreshing, 0); }
        }

        private void StartWatching(GitRepository repo)
        {
            if (!Directory.Exists(repo.Root)) return;
            try
            {
                repo.Debounce = new Timer(_ => Refresh(repo), null, Timeout.Infinite, Timeout.Infinite);
                var w = new FileSystemWatcher(repo.Root)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.DirectoryName,
                    InternalBufferSize = 64 * 1024,
                };
                FileSystemEventHandler h = (s, e) => OnFileEvent(repo, e.FullPath);
                w.Changed += h; w.Created += h; w.Deleted += h;
                w.Renamed += (s, e) => { OnFileEvent(repo, e.FullPath); OnFileEvent(repo, e.OldFullPath); };
                w.Error += (s, e) => Schedule(repo);
                w.EnableRaisingEvents = true;
                repo.Watcher = w;
            }
            catch (ArgumentException) { }
            catch (IOException) { }
        }

        private void OnFileEvent(GitRepository repo, string path)
        {
            var relative = path.Length > repo.Root.Length ? path.Substring(repo.Root.Length).TrimStart('\\') : "";
            var segments = relative.Split('\\');
            if (segments.Length > 0 && segments[0] == ".git")
            {
                // Inside .git only HEAD and the index matter (branch switches, commits, staging); refs and logs are noise.
                if (segments.Length == 2 && (segments[1] == "HEAD" || segments[1] == "index")) Schedule(repo);
                return;
            }
            foreach (var s in segments) if (s.Length > 0 && _noise.Contains(s)) return;
            Schedule(repo);
        }

        private void Schedule(GitRepository repo)
        {
            if (Volatile.Read(ref _disposed) == 0) repo.Debounce?.Change(_debounceMs, Timeout.Infinite);
        }

        // ---- base branch and comparison -------------------------------------------------------

        /// <summary>
        /// The branch to compare against: the configured one, or the nearest of origin/HEAD, main, master and develop
        /// (fewest commits since the common ancestor). Null base means none was found.
        /// </summary>
        public (string? baseRef, string? mergeBase, string? error) ResolveBase(GitRepository repo)
        {
            var configured = _baseOverride(repo.Root);
            var candidates = new List<string>();
            if (!string.IsNullOrEmpty(configured)) candidates.Add(configured!);
            else
            {
                var head = _git.Run(repo.Root, "symbolic-ref", "--short", "refs/remotes/origin/HEAD");
                if (head.Ok && head.Output.Trim().Length > 0) candidates.Add(head.Output.Trim());
                candidates.AddRange(BaseCandidates);
            }

            var current = repo.State?.Status.Branch;
            string? bestRef = null, bestBase = null;
            var bestDistance = int.MaxValue;
            foreach (var c in candidates.Distinct())
            {
                if (string.IsNullOrEmpty(configured) && string.Equals(c, current, StringComparison.Ordinal)) continue; // never compare a branch with itself
                if (!_git.Run(repo.Root, "rev-parse", "--verify", "--quiet", c + "^{commit}").Ok) continue;
                var mb = _git.Run(repo.Root, "merge-base", "HEAD", c);
                if (!mb.Ok) continue;
                var mergeBase = mb.Output.Trim();
                var count = _git.Run(repo.Root, "rev-list", "--count", mergeBase + "..HEAD");
                if (!count.Ok || !int.TryParse(count.Output.Trim(), out var distance)) continue;
                if (distance < bestDistance) { bestDistance = distance; bestRef = c; bestBase = mergeBase; }
            }
            if (bestRef == null)
                return (null, null, string.IsNullOrEmpty(configured)
                    ? "No base branch found (looked for origin/HEAD, main, master, develop). Set repos[...].baseBranch in the config."
                    : "The configured base branch \"" + configured + "\" was not found.");
            return (bestRef, bestBase, null);
        }

        /// <summary>Everything that differs from the base branch's common ancestor: committed, staged, unstaged and untracked.</summary>
        public BranchComparison CompareWithBase(GitRepository repo)
        {
            if (repo.CachedComparison != null && repo.CachedComparisonVersion == repo.Version) return repo.CachedComparison;

            var comparison = new BranchComparison();
            var (baseRef, mergeBase, error) = ResolveBase(repo);
            comparison.BaseRef = baseRef; comparison.MergeBase = mergeBase; comparison.Error = error;
            if (baseRef != null && mergeBase != null)
            {
                var diff = _git.Run(repo.Root, "diff", "--name-status", "-z", "-M", mergeBase);
                if (diff.Ok) comparison.Files.AddRange(GitParsers.ParseNameStatus(diff.Output));
                else comparison.Error = diff.Error.Trim();

                // New files that were never added to git still belong to this branch's work.
                var known = new HashSet<string>(comparison.Files.Select(f => f.RelativePath), StringComparer.OrdinalIgnoreCase);
                foreach (var f in repo.State?.Status.Files ?? new List<GitChangedFile>())
                    if (f.Kind == GitChangeKind.Untracked && known.Add(f.RelativePath)) comparison.Files.Add(f); // folders too: the view lists their files
            }
            repo.CachedComparison = comparison;
            repo.CachedComparisonVersion = repo.Version;
            return comparison;
        }

        /// <summary>Writes a file as it was at a revision to a temp file (for the diff window). Null if it did not exist there.</summary>
        public string? ExtractAtRevision(GitRepository repo, string revision, string relativePath, string tempDirectory)
        {
            var result = _git.Run(repo.Root, "show", revision + ":" + relativePath.Replace('\\', '/'));
            if (!result.Ok) return null;
            Directory.CreateDirectory(tempDirectory);
            var target = Path.Combine(tempDirectory, revision.Substring(0, Math.Min(8, revision.Length)).Replace('/', '_') + "-" + Path.GetFileName(relativePath));
            File.WriteAllText(target, result.Output, new System.Text.UTF8Encoding(false));
            return target;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            foreach (var r in _repos)
            {
                if (r.Watcher != null) { r.Watcher.EnableRaisingEvents = false; r.Watcher.Dispose(); }
                r.Debounce?.Dispose();
            }
        }
    }
}
