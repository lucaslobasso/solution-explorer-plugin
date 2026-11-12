using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Explorer.Core.Config;
using Explorer.Core.Git;
using Explorer.Core.Indexing;
using Explorer.Core.Model;
using Explorer.Core.Rules;
using Explorer.Core.Search;
using Explorer.Core.ViewModels;

namespace Explorer.Core
{
    /// <summary>
    /// Everything for one open solution: its structure, the configured views, the file index (built in the
    /// background), git status and the watchers that keep them current. Host-free.
    /// </summary>
    public sealed class ExplorerSession : IDisposable
    {
        private sealed class GitHolder { public volatile GitService? Git; }

        private sealed class Built
        {
            public SolutionModel Solution = null!;
            public ConfigLoadResult Config = null!;
            public IReadOnlyList<IExplorerView> Views = null!;
            public NameRuleSet Rules = null!;
            public IndexBuilder Builder = null!;
            public GitService? Git;
        }

        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly SearchService _search = new SearchService();
        private readonly string _solutionPath;
        private readonly string? _userConfigPath;
        private readonly IReadOnlyList<string> _gitHints;
        private readonly object _gate = new object();
        private IndexBuilder _builder;
        private readonly KindStore _kinds;
        private readonly string _kindCacheFile;
        private IndexWatcher? _watcher;
        private GitService? _git;
        private FileSystemWatcher[] _configWatchers = new FileSystemWatcher[0];
        private Timer? _configTimer;
        private volatile FileIndex _index = FileIndex.Empty;
        private int _rebuildRunning;
        private int _rebuildQueued;

        private ExplorerSession(string solutionPath, string? userConfigPath, IReadOnlyList<string> gitHints, Built b, StateStore state)
        {
            _solutionPath = solutionPath; _userConfigPath = userConfigPath; _gitHints = gitHints; State = state;
            Solution = b.Solution; Configuration = b.Config; Views = b.Views; Rules = b.Rules; _builder = b.Builder; _git = b.Git;

            // What each C# file declares is cached next to the solution's other per-user data (.vs), so a restart reuses it.
            _kindCacheFile = Path.Combine(b.Solution.Directory, ".vs", b.Solution.Name, "slnexplorer", "kinds.bin");
            _kinds = KindStore.Load(_kindCacheFile);
        }

        public SolutionModel Solution { get; private set; }
        public ConfigLoadResult Configuration { get; private set; }
        public ExplorerConfig Config => Configuration.Config;
        public NameRuleSet Rules { get; private set; }
        /// <summary>UI-thread only: one navigation model per configured view, in config order.</summary>
        public IReadOnlyList<IExplorerView> Views { get; private set; }
        public FileIndex Index => _index;
        public bool IndexReady { get; private set; }
        /// <summary>Null when git is not installed.</summary>
        public GitService? Git => _git;
        /// <summary>The remembered view and position, and the pinned items.</summary>
        public StateStore State { get; }

        /// <summary>Raised on a background thread when a new index snapshot is ready.</summary>
        public event Action? IndexUpdated;
        /// <summary>Raised on a background thread when files or folders changed on disk.</summary>
        public event Action? FilesChanged;
        /// <summary>Raised on a background thread after the config files changed and views were rebuilt.</summary>
        public event Action? ConfigChanged;
        /// <summary>Raised on a background thread when git status changed (markers and the Changes view need a refresh).</summary>
        public event Action? GitChanged;

        /// <param name="gitHintDirectories">Extra folders to look for git.exe in (for example the git Visual Studio ships).</param>
        public static ExplorerSession Open(string solutionPath, string? userConfigPath = null, IEnumerable<string>? gitHintDirectories = null)
        {
            var hints = (gitHintDirectories ?? new string[0]).ToList();
            var state = new StateStore(Path.Combine(Path.GetDirectoryName(solutionPath) ?? "", ".vs",
                Path.GetFileNameWithoutExtension(solutionPath), "slnexplorer", "state.json"));
            var built = Build(solutionPath, userConfigPath, hints, state);
            var session = new ExplorerSession(solutionPath, userConfigPath, hints, built, state);
            session.StartWatchers();
            session.StartGit();
            Task.Run(() => session.Rebuild(), session._cts.Token);
            return session;
        }

        private static Built Build(string solutionPath, string? userConfigPath, IReadOnlyList<string> gitHints, StateStore state)
        {
            var dir = Path.GetDirectoryName(solutionPath);
            var config = ConfigLoader.Load(dir, userConfigPath);
            var noise = (config.Config.Noise ?? new List<string>(IndexBuilder.DefaultNoise)).ToArray();

            // Rows ask git for their marker while they are created, so the lister and the views get a late-bound lookup.
            var holder = new GitHolder();
            Func<string, bool, string?> badge = (p, isDir) => holder.Git?.BadgeFor(p, isDir);

            var lister = new DirectoryLister(noise, badge);
            var solution = SolutionReader.Load(solutionPath, lister);

            // The Pinned view lists what the user pinned (folders can be drilled into). Missing items are skipped.
            Func<IReadOnlyList<ExplorerNode>> pinned = () =>
            {
                var nodes = new List<ExplorerNode>();
                foreach (var p in state.Pinned)
                {
                    var name = Path.GetFileName(p.TrimEnd('\\'));
                    ExplorerNode? node = Directory.Exists(p) ? ExplorerNode.Folder(name, p, lister.List)
                        : File.Exists(p) ? ExplorerNode.File(name, p) : null;
                    if (node == null) continue;
                    node.Badge = badge(p, node.Kind == NodeKind.Folder);
                    nodes.Add(node);
                }
                return nodes;
            };
            var gitPath = GitRunner.Locate(gitHints);
            if (gitPath != null)
                holder.Git = new GitService(new GitRunner(gitPath), solution.ContentRoots(), noise,
                    repoRoot => BaseOverride(config.Config, solution.Directory, repoRoot));

            var rules = new NameRuleSet(config.Config.NameRules);
            var views = (config.Config.Views ?? new List<ViewConfig>())
                .Select(v => ViewFactory.Create(v, solution, rules, noise, () => holder.Git, badge, pinned)).ToList();
            if (views.Count == 0) views.Add(new ColumnsViewModel(solution.Roots, solution.Projects));
            return new Built { Solution = solution, Config = config, Views = views, Rules = rules, Builder = new IndexBuilder(noise), Git = holder.Git };
        }

        /// <summary>repos: { "src/Erp": { "baseBranch": "develop" } } (path relative to the solution, absolute, or just the repo folder name).</summary>
        private static string? BaseOverride(ExplorerConfig config, string solutionDir, string repoRoot)
        {
            if (config.Repos == null) return null;
            foreach (var kv in config.Repos)
            {
                var full = Path.IsPathRooted(kv.Key) ? kv.Key : Path.GetFullPath(Path.Combine(solutionDir, kv.Key));
                if (string.Equals(full.TrimEnd('\\'), repoRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(kv.Key, Path.GetFileName(repoRoot.TrimEnd('\\')), StringComparison.OrdinalIgnoreCase))
                    return kv.Value?.BaseBranch;
            }
            return null;
        }

        private void StartGit()
        {
            var git = _git;
            if (git == null) return;
            git.Changed += () => GitChanged?.Invoke();
            git.Start();
        }

        private void StartWatchers()
        {
            var noise = (Config.Noise ?? new List<string>(IndexBuilder.DefaultNoise)).ToArray();
            _watcher?.Dispose();
            _watcher = new IndexWatcher(Solution.ContentRoots(), noise, OnDiskChanged);

            foreach (var w in _configWatchers) w.Dispose();
            var watchers = new List<FileSystemWatcher>();
            var dirs = new List<(string dir, string file)>
            {
                (Path.GetDirectoryName(ConfigLoader.UserConfigPath)!, Path.GetFileName(ConfigLoader.UserConfigPath)),
            };
            if (_userConfigPath != null) dirs[0] = (Path.GetDirectoryName(_userConfigPath)!, Path.GetFileName(_userConfigPath));
            dirs.Add((Solution.Directory, ConfigLoader.SharedFileName));
            dirs.Add((Solution.Directory, ConfigLoader.PersonalFileName));
            foreach (var (dir, file) in dirs)
            {
                if (!Directory.Exists(dir)) continue;
                try
                {
                    var w = new FileSystemWatcher(dir, file) { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size };
                    w.Changed += (s, e) => ScheduleConfigReload();
                    w.Created += (s, e) => ScheduleConfigReload();
                    w.Deleted += (s, e) => ScheduleConfigReload();
                    w.Renamed += (s, e) => ScheduleConfigReload();
                    w.EnableRaisingEvents = true;
                    watchers.Add(w);
                }
                catch (ArgumentException) { }
                catch (IOException) { }
            }
            _configWatchers = watchers.ToArray();
            _configTimer ??= new Timer(_ => ReloadConfig(), null, Timeout.Infinite, Timeout.Infinite);
        }

        private void ScheduleConfigReload() => _configTimer?.Change(400, Timeout.Infinite);

        /// <summary>
        /// Re-reads the config files and rebuilds the views. A config with errors keeps working: broken files are
        /// skipped and the errors are available in <see cref="Configuration"/>.
        /// </summary>
        public void ReloadConfig()
        {
            if (_cts.IsCancellationRequested) return;
            try
            {
                var b = Build(_solutionPath, _userConfigPath, _gitHints, State);
                GitService? old;
                lock (_gate)
                {
                    old = _git;
                    Solution = b.Solution; Configuration = b.Config; Views = b.Views; Rules = b.Rules; _builder = b.Builder; _git = b.Git;
                }
                old?.Dispose();
                StartWatchers();
                StartGit();
                ConfigChanged?.Invoke();
                Task.Run(() => Rebuild());
            }
            catch (Exception) { /* keep the previous, working state */ }
        }

        public IReadOnlyList<SearchHit> Search(string query, int limit, CancellationToken ct, SearchFilter? filter = null) =>
            _search.Search(_index, query, limit, ct, filter);

        private void OnDiskChanged()
        {
            FilesChanged?.Invoke();
            Rebuild();
        }

        /// <summary>Rebuilds the index off the calling thread. Overlapping requests collapse into one follow-up run.</summary>
        private void Rebuild()
        {
            if (Interlocked.Exchange(ref _rebuildRunning, 1) == 1) { Volatile.Write(ref _rebuildQueued, 1); return; }
            try
            {
                do
                {
                    Volatile.Write(ref _rebuildQueued, 0);
                    if (_cts.IsCancellationRequested) return;
                    IndexBuilder builder; SolutionModel solution;
                    lock (_gate) { builder = _builder; solution = Solution; }
                    var built = builder.Build(solution.ContentRoots(), _cts.Token);
                    // Cached kinds are filled in right away; the rest are scanned in the background, then we announce again.
                    _kinds.Apply(built, _cts.Token, () => { _kinds.Save(_kindCacheFile); IndexUpdated?.Invoke(); });
                    _index = built;
                    IndexReady = true;
                    IndexUpdated?.Invoke();
                } while (Volatile.Read(ref _rebuildQueued) == 1);
            }
            catch (OperationCanceledException) { }
            finally { Volatile.Write(ref _rebuildRunning, 0); }
        }

        public void Dispose()
        {
            _cts.Cancel();
            _watcher?.Dispose();
            _git?.Dispose();
            State.Dispose();
            foreach (var w in _configWatchers) w.Dispose();
            _configTimer?.Dispose();
            _cts.Dispose();
        }
    }
}
