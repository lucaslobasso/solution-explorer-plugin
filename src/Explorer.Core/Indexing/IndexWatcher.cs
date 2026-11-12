using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace Explorer.Core.Indexing
{
    /// <summary>
    /// Watches the indexed roots for files and folders appearing, disappearing or being renamed, and calls
    /// back once after a quiet period (PLAN.md 4.1). Content edits are ignored on purpose, and changes
    /// inside noise folders (bin, obj, .git, ...) never fire, so builds and git do not cause work.
    /// </summary>
    public sealed class IndexWatcher : IDisposable
    {
        private readonly List<FileSystemWatcher> _watchers = new List<FileSystemWatcher>();
        private readonly HashSet<string> _noise;
        private readonly Timer _timer;
        private readonly Action _onChanged;
        private readonly int _quietMs;
        private int _disposed;

        public IndexWatcher(IEnumerable<string> roots, IEnumerable<string> noise, Action onChanged, int quietMs = 300)
        {
            _noise = new HashSet<string>(noise, StringComparer.OrdinalIgnoreCase);
            _onChanged = onChanged;
            _quietMs = quietMs;
            _timer = new Timer(_ => Fire(), null, Timeout.Infinite, Timeout.Infinite);

            foreach (var root in roots)
            {
                if (!Directory.Exists(root)) continue;
                try
                {
                    var w = new FileSystemWatcher(root)
                    {
                        IncludeSubdirectories = true,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
                        InternalBufferSize = 64 * 1024,
                    };
                    w.Created += (s, e) => Touch(e.FullPath);
                    w.Deleted += (s, e) => Touch(e.FullPath);
                    w.Renamed += (s, e) => { Touch(e.FullPath); Touch(e.OldFullPath); };
                    w.Error += (s, e) => Schedule(); // buffer overflow: just rescan
                    w.EnableRaisingEvents = true;
                    _watchers.Add(w);
                }
                catch (ArgumentException) { }
                catch (IOException) { }
            }
        }

        private void Touch(string path)
        {
            if (IsNoise(path)) return;
            Schedule();
        }

        internal bool IsNoise(string path)
        {
            foreach (var segment in path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                if (segment.Length > 0 && _noise.Contains(segment)) return true;
            return false;
        }

        private void Schedule()
        {
            if (Volatile.Read(ref _disposed) == 0) _timer.Change(_quietMs, Timeout.Infinite);
        }

        private void Fire()
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            try { _onChanged(); } catch { /* a failing consumer must not kill the timer thread */ }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            foreach (var w in _watchers) { w.EnableRaisingEvents = false; w.Dispose(); }
            _timer.Dispose();
        }
    }
}
