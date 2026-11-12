using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Explorer.Core.Indexing;
using Explorer.Core.Model;
using Explorer.Core.Search;
using Explorer.Core.ViewModels;

namespace Explorer.Core
{
    /// <summary>
    /// Everything for one open solution: its structure, the navigation view model, the file index
    /// (built in the background) and the watcher that keeps it current. Host-free.
    /// </summary>
    public sealed class ExplorerSession : IDisposable
    {
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly IndexBuilder _builder;
        private readonly SearchService _search = new SearchService();
        private IndexWatcher? _watcher;
        private volatile FileIndex _index = FileIndex.Empty;
        private int _rebuildRunning;
        private int _rebuildQueued;

        private ExplorerSession(SolutionModel solution, ColumnsViewModel columns, IndexBuilder builder)
        {
            Solution = solution; Columns = columns; _builder = builder;
        }

        public SolutionModel Solution { get; }
        /// <summary>UI-thread only: navigation state.</summary>
        public ColumnsViewModel Columns { get; }
        public FileIndex Index => _index;
        public bool IndexReady { get; private set; }

        /// <summary>Raised on a background thread when a new index snapshot is ready.</summary>
        public event Action? IndexUpdated;
        /// <summary>Raised on a background thread when files or folders changed on disk.</summary>
        public event Action? FilesChanged;

        public static ExplorerSession Open(string solutionPath, string[]? noise = null)
        {
            noise ??= IndexBuilder.DefaultNoise;
            var lister = new DirectoryLister(noise);
            var solution = SolutionReader.Load(solutionPath, lister);
            var session = new ExplorerSession(solution, new ColumnsViewModel(solution.Roots), new IndexBuilder(noise));
            var roots = solution.ContentRoots();
            session._watcher = new IndexWatcher(roots, noise, session.OnDiskChanged);
            Task.Run(() => session.Rebuild(), session._cts.Token);
            return session;
        }

        public System.Collections.Generic.IReadOnlyList<SearchHit> Search(string query, int limit, CancellationToken ct) =>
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
                    _index = _builder.Build(Solution.ContentRoots(), _cts.Token);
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
            _cts.Dispose();
        }
    }
}
