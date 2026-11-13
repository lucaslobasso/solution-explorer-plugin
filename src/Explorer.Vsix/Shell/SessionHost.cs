using System;
using System.Threading.Tasks;
using Explorer.Core;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Events;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Threading;
using Task = System.Threading.Tasks.Task;

namespace Explorer.Vsix.Shell
{
    /// <summary>
    /// Follows the open solution. The session (file index, watcher) is only created once the explorer is
    /// first needed, and is dropped when the solution closes, so an unused explorer costs nothing.
    /// </summary>
    internal sealed class SessionHost : IDisposable
    {
        private readonly AsyncPackage _package;
        private ExplorerSession? _session;
        private string? _loadedFor;
        private bool _wanted;

        public SessionHost(AsyncPackage package) => _package = package;

        /// <summary>Raised on the UI thread when the session was created, replaced or removed.</summary>
        public event Action<ExplorerSession?>? SessionChanged;

        public async Task InitializeAsync()
        {
            await _package.JoinableTaskFactory.SwitchToMainThreadAsync();
            SolutionEvents.OnAfterOpenSolution += OnSolutionChanged;
            SolutionEvents.OnAfterCloseSolution += OnSolutionChanged;
        }

        /// <summary>Called when the explorer window is first shown. Returns quickly; the session arrives via the event.</summary>
        public void Want()
        {
            _wanted = true;
            Reload();
        }

        public ExplorerSession? Current => _session;

        private void OnSolutionChanged(object sender, EventArgs e) => Reload();

        private void Reload()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!_wanted) return;
            var path = CurrentSolutionFile();
            if (string.Equals(path, _loadedFor, StringComparison.OrdinalIgnoreCase) && (_session != null || path == null)) return;

            _loadedFor = path;
            var old = _session;
            _session = null;
            SessionChanged?.Invoke(null);
            old?.Dispose();
            if (path == null) return;

            _package.JoinableTaskFactory.RunAsync(async () =>
            {
                ExplorerSession? created = null;
                await TaskScheduler.Default;
                try { created = ExplorerSession.Open(path); }
                catch (Exception ex) { ActivityLog.TryLogError("SolutionExplorerPlus", "Could not open " + path + ": " + ex); }
                await _package.JoinableTaskFactory.SwitchToMainThreadAsync();
                if (created == null || !string.Equals(_loadedFor, path, StringComparison.OrdinalIgnoreCase)) { created?.Dispose(); return; }
                _session = created;
                SessionChanged?.Invoke(created);
            }).FileAndForget("explorer/openSession");
        }

        private static string? CurrentSolutionFile()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!(Package.GetGlobalService(typeof(SVsSolution)) is IVsSolution sln)) return null;
            if (sln.GetSolutionInfo(out _, out var file, out _) != 0 || string.IsNullOrEmpty(file)) return null;
            return file;
        }

        public void Dispose()
        {
            SolutionEvents.OnAfterOpenSolution -= OnSolutionChanged;
            SolutionEvents.OnAfterCloseSolution -= OnSolutionChanged;
            _session?.Dispose();
        }
    }
}
