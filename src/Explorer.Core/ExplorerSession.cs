using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Explorer.Core.Config;
using Explorer.Core.Indexing;
using Explorer.Core.Model;
using Explorer.Core.Rules;
using Explorer.Core.Search;
using Explorer.Core.ViewModels;

namespace Explorer.Core
{
    /// <summary>
    /// Everything for one open solution: its structure, the configured views, the file index (built in the
    /// background) and the watchers that keep both current. Host-free.
    /// </summary>
    public sealed class ExplorerSession : IDisposable
    {
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly SearchService _search = new SearchService();
        private readonly string _solutionPath;
        private readonly string? _userConfigPath;
        private readonly object _gate = new object();
        private IndexBuilder _builder;
        private IndexWatcher? _watcher;
        private FileSystemWatcher[] _configWatchers = new FileSystemWatcher[0];
        private Timer? _configTimer;
        private volatile FileIndex _index = FileIndex.Empty;
        private int _rebuildRunning;
        private int _rebuildQueued;

        private ExplorerSession(string solutionPath, string? userConfigPath, SolutionModel solution, ConfigLoadResult config,
            IReadOnlyList<IExplorerView> views, NameRuleSet rules, IndexBuilder builder)
        {
            _solutionPath = solutionPath; _userConfigPath = userConfigPath;
            Solution = solution; Configuration = config; Views = views; Rules = rules; _builder = builder;
        }

        public SolutionModel Solution { get; private set; }
        public ConfigLoadResult Configuration { get; private set; }
        public ExplorerConfig Config => Configuration.Config;
        public NameRuleSet Rules { get; private set; }
        /// <summary>UI-thread only: one navigation model per configured view, in config order.</summary>
        public IReadOnlyList<IExplorerView> Views { get; private set; }
        public FileIndex Index => _index;
        public bool IndexReady { get; private set; }

        /// <summary>Raised on a background thread when a new index snapshot is ready.</summary>
        public event Action? IndexUpdated;
        /// <summary>Raised on a background thread when files or folders changed on disk.</summary>
        public event Action? FilesChanged;
        /// <summary>Raised on a background thread after the config files changed and views were rebuilt.</summary>
        public event Action? ConfigChanged;

        public static ExplorerSession Open(string solutionPath, string? userConfigPath = null)
        {
            var (solution, config, views, rules, builder) = Build(solutionPath, userConfigPath);
            var session = new ExplorerSession(solutionPath, userConfigPath, solution, config, views, rules, builder);
            session.StartWatchers();
            Task.Run(() => session.Rebuild(), session._cts.Token);
            return session;
        }

        private static (SolutionModel, ConfigLoadResult, IReadOnlyList<IExplorerView>, NameRuleSet, IndexBuilder) Build(string solutionPath, string? userConfigPath)
        {
            var dir = Path.GetDirectoryName(solutionPath);
            var config = ConfigLoader.Load(dir, userConfigPath);
            var noise = (config.Config.Noise ?? new List<string>(IndexBuilder.DefaultNoise)).ToArray();
            var solution = SolutionReader.Load(solutionPath, new DirectoryLister(noise));
            var rules = new NameRuleSet(config.Config.NameRules);
            var views = (config.Config.Views ?? new List<ViewConfig>())
                .Select(v => ViewFactory.Create(v, solution, rules, noise)).ToList();
            if (views.Count == 0) views.Add(new ColumnsViewModel(solution.Roots, solution.Projects));
            return (solution, config, views, rules, new IndexBuilder(noise));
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
                var (solution, config, views, rules, builder) = Build(_solutionPath, _userConfigPath);
                lock (_gate)
                {
                    Solution = solution; Configuration = config; Views = views; Rules = rules; _builder = builder;
                }
                StartWatchers();
                ConfigChanged?.Invoke();
                Task.Run(() => Rebuild());
            }
            catch (Exception) { /* keep the previous, working state */ }
        }

        public IReadOnlyList<SearchHit> Search(string query, int limit, CancellationToken ct) =>
            _search.Search(_index, query, limit, ct);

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
                    _index = builder.Build(solution.ContentRoots(), _cts.Token);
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
            foreach (var w in _configWatchers) w.Dispose();
            _configTimer?.Dispose();
            _cts.Dispose();
        }
    }
}
