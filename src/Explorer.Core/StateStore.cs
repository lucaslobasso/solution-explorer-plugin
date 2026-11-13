using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Newtonsoft.Json;

namespace Explorer.Core
{
    /// <summary>What is remembered between sessions for one solution (stored under .vs, never shared).</summary>
    public sealed class ExplorerState
    {
        public string? ActiveView { get; set; }
        /// <summary>The last selected file or folder in each view, by view id.</summary>
        public Dictionary<string, string> Selected { get; set; } = new Dictionary<string, string>();
        public List<string> Pinned { get; set; } = new List<string>();
    }

    /// <summary>
    /// Loads and saves <see cref="ExplorerState"/>: the view you were in, where you were in it, and your pinned items.
    /// Saves are debounced so moving through a list does not write to disk on every key.
    /// </summary>
    public sealed class StateStore : IDisposable
    {
        private readonly string _file;
        private readonly object _gate = new object();
        private readonly Timer _timer;
        private ExplorerState _state;

        public StateStore(string file)
        {
            _file = file;
            _state = Read(file);
            _timer = new Timer(_ => Save(), null, Timeout.Infinite, Timeout.Infinite);
        }

        /// <summary>Raised (on the calling thread) when the pinned list changed.</summary>
        public event Action? PinsChanged;

        public string? ActiveView { get { lock (_gate) return _state.ActiveView; } }

        public string? SelectedIn(string viewId)
        {
            lock (_gate) return _state.Selected.TryGetValue(viewId, out var p) ? p : null;
        }

        /// <summary>Remember where the user is. Cheap to call often; the write happens a moment later.</summary>
        public void Remember(string viewId, string? selectedPath)
        {
            lock (_gate)
            {
                var changed = _state.ActiveView != viewId;
                _state.ActiveView = viewId;
                if (selectedPath != null && (!_state.Selected.TryGetValue(viewId, out var old) || old != selectedPath))
                {
                    _state.Selected[viewId] = selectedPath;
                    changed = true;
                }
                if (!changed) return;
            }
            _timer.Change(1000, Timeout.Infinite);
        }

        public IReadOnlyList<string> Pinned { get { lock (_gate) return _state.Pinned.ToList(); } }

        public bool IsPinned(string path)
        {
            lock (_gate) return _state.Pinned.Any(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Pin or unpin. Returns true when the path is pinned afterwards.</summary>
        public bool TogglePin(string path)
        {
            bool pinned;
            lock (_gate)
            {
                var existing = _state.Pinned.FindIndex(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
                if (existing >= 0) { _state.Pinned.RemoveAt(existing); pinned = false; }
                else { _state.Pinned.Add(path); pinned = true; }
            }
            _timer.Change(300, Timeout.Infinite);
            PinsChanged?.Invoke();
            return pinned;
        }

        public void Save()
        {
            string json;
            lock (_gate) json = JsonConvert.SerializeObject(_state, Formatting.Indented);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
                var temp = _file + ".tmp";
                File.WriteAllText(temp, json);
                if (File.Exists(_file)) File.Delete(_file);
                File.Move(temp, _file);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { /* losing state only costs a position */ }
        }

        private static ExplorerState Read(string file)
        {
            try
            {
                if (File.Exists(file)) return JsonConvert.DeserializeObject<ExplorerState>(File.ReadAllText(file)) ?? new ExplorerState();
            }
            catch (Exception ex) when (ex is IOException || ex is JsonException || ex is UnauthorizedAccessException) { }
            return new ExplorerState();
        }

        public void Dispose()
        {
            _timer.Dispose();
            Save();
        }
    }
}
