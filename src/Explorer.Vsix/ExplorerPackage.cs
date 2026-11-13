using System;
using System.ComponentModel.Design;
using System.Runtime.InteropServices;
using System.Threading;
using Explorer.Vsix.Shell;
using Explorer.Vsix.UI;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Task = System.Threading.Tasks.Task;

namespace Explorer.Vsix
{
    /// <summary>
    /// Package entry point. Loads in the background so Visual Studio startup and solution load are
    /// never blocked (spec section 9). The file index is only built once the explorer is first shown.
    /// </summary>
    [PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
    [InstalledProductRegistration("Solution Explorer Plus", "Full-screen, keyboard-first Solution Explorer replacement.", "0.1.0")]
    [ProvideMenuResource("Menus.ctmenu", 1)]
    // Style = MDI + the document-well window puts the tool window in the editor area, like a document tab.
    [ProvideToolWindow(typeof(ExplorerToolWindow),
        Style = VsDockStyle.MDI,
        Window = DocumentWellGuid,
        MultiInstances = false)]
    [Guid(PackageGuidString)]
    public sealed class ExplorerPackage : AsyncPackage
    {
        public const string PackageGuidString = "b3a2f8d1-6c0e-4d57-9a1b-2e7c4f9d8a30";
        public const string CommandSetGuidString = "5e9d4c72-1a38-4f6b-b0d2-8c3a7e1f6b94";
        public const int ShowExplorerCommandId = 0x0100;
        public const int RevealCommandId = 0x0101;
        private const string DocumentWellGuid = "3ae79031-e1bc-11d0-8f78-00a0c9110057";

        private SessionHost? _host;
        private readonly FrameTracker _tracker = new FrameTracker();
        private IVsUIShell7? _shell7;
        private uint _frameEventsCookie;
        private ExplorerControl? _control;

        protected override async Task InitializeAsync(CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
        {
            await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

            _host = new SessionHost(this);
            await _host.InitializeAsync();

            _shell7 = await GetServiceAsync(typeof(SVsUIShell)) as IVsUIShell7;
            if (_shell7 != null) _frameEventsCookie = _shell7.AdviseWindowFrameEvents(_tracker);
            _tracker.ExplorerHidden += OnExplorerHidden;

            if (await GetServiceAsync(typeof(IMenuCommandService)) is OleMenuCommandService commands)
            {
                var id = new CommandID(new Guid(CommandSetGuidString), ShowExplorerCommandId);
                commands.AddCommand(new MenuCommand((s, e) => Toggle(), id));
                var reveal = new CommandID(new Guid(CommandSetGuidString), RevealCommandId);
                commands.AddCommand(new MenuCommand((s, e) => RevealCurrentFile(), reveal));
            }
        }

        /// <summary>Called by the tool window once it exists: pin it and connect the screen to the session.</summary>
        internal void WireWindow(ExplorerToolWindow window)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (window.Frame is IVsWindowFrame frame)
            {
                _tracker.ExplorerFrame = frame;
                // Pinned tabs sit at the left and survive "Close All But Pinned" (spike 1).
                frame.SetProperty((int)__VSFPROPID5.VSFPROPID_IsPinned, true);
            }

            var control = _control = window.Control;
            control.OpenFileRequested += OpenFile;
            control.KeyHintAccepted += OnKeyHintAccepted;
            control.KeyHintDismissed += OnKeyHintDismissed;
            control.KeyHintVisible = !KeyAssigner.WasOffered;

            var operations = new OperationsController(JoinableTaskFactory, window, control, () => _host?.Current, new DteProjectSync(() => _host?.Current),
                new RecycleBin(), SetStatus, OpenFile);
            control.CommandRequested += operations.Execute;

            if (_host != null)
            {
                _host.SessionChanged += s => control.Bind(s);
                _host.Want();
                control.Bind(_host.Current);
            }
        }

        private void Toggle()
        {
            JoinableTaskFactory.RunAsync(async () =>
            {
                await JoinableTaskFactory.SwitchToMainThreadAsync(DisposalToken);

                var current = ActiveFrame();
                if (_tracker.IsExplorer(current))
                {
                    // Already in the explorer: go back to the file we came from.
                    if (_tracker.LastDocument != null) ErrorHandler.ThrowOnFailure(_tracker.LastDocument.Show());
                    if (ToggleMode) _tracker.ExplorerFrame?.Hide();
                    return;
                }

                _tracker.RememberCurrentDocument(current);
                var window = await ShowToolWindowAsync(typeof(ExplorerToolWindow), 0, create: true, cancellationToken: DisposalToken);
                await JoinableTaskFactory.SwitchToMainThreadAsync(DisposalToken);
                if (window?.Frame is IVsWindowFrame frame)
                {
                    ErrorHandler.ThrowOnFailure(frame.Show());
                    _control?.FocusColumns();
                }
            }).FileAndForget("explorer/toggle");
        }

        /// <summary>Show the explorer with the file you are editing selected (spec: a manual hotkey, never automatic).</summary>
        private void RevealCurrentFile()
        {
            JoinableTaskFactory.RunAsync(async () =>
            {
                await JoinableTaskFactory.SwitchToMainThreadAsync(DisposalToken);

                // Read the file before switching tabs. From inside the explorer, use the file we came from.
                var current = ActiveFrame();
                var source = _tracker.IsExplorer(current) || !FrameTracker.IsDocumentFrame(current) ? _tracker.LastDocument : current;
                var path = DocumentPath(source);

                _tracker.RememberCurrentDocument(current);
                var window = await ShowToolWindowAsync(typeof(ExplorerToolWindow), 0, create: true, cancellationToken: DisposalToken);
                await JoinableTaskFactory.SwitchToMainThreadAsync(DisposalToken);
                if (window?.Frame is IVsWindowFrame frame) ErrorHandler.ThrowOnFailure(frame.Show());

                if (path == null) SetStatus("There is no open file to reveal.");
                else if (_control == null || !_control.Reveal(path)) SetStatus("This file is not part of the open solution: " + System.IO.Path.GetFileName(path));
            }).FileAndForget("explorer/reveal");
        }

        private static string? DocumentPath(IVsWindowFrame? frame)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (frame == null) return null;
            return frame.GetProperty((int)__VSFPROPID.VSFPROPID_pszMkDocument, out var doc) == VSConstants.S_OK && doc is string s && s.Length > 0 ? s : null;
        }

        // "Close All Tabs" closes our document-area window and Visual Studio does not let a window refuse
        // that (spike 2), so the explorer simply comes back right away, pinned, without taking focus.
        private DateTime _lastReshow = DateTime.MinValue;

        /// <summary>How many times the explorer had to be brought back after being closed (shown in the debug self-test).</summary>
        internal static int ReshowCount;

        private void OnExplorerHidden()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            System.Threading.Interlocked.Increment(ref ReshowCount);
            if (IsShuttingDown() || ToggleMode) return; // in show/hide mode, closing the explorer is the point
            if (DateTime.UtcNow - _lastReshow < TimeSpan.FromMilliseconds(500)) return; // never fight a loop
            _lastReshow = DateTime.UtcNow;

            JoinableTaskFactory.RunAsync(async () =>
            {
                await Task.Delay(150);
                await JoinableTaskFactory.SwitchToMainThreadAsync(DisposalToken);
                if (IsShuttingDown()) return;
                var window = await ShowToolWindowAsync(typeof(ExplorerToolWindow), 0, create: true, cancellationToken: DisposalToken);
                await JoinableTaskFactory.SwitchToMainThreadAsync(DisposalToken);
                if (window?.Frame is IVsWindowFrame frame)
                {
                    frame.ShowNoActivate();
                    frame.SetProperty((int)__VSFPROPID5.VSFPROPID_IsPinned, true);
                }
            }).FileAndForget("explorer/reshow");
        }

        private static bool IsShuttingDown()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!(Package.GetGlobalService(typeof(SVsShell)) is IVsShell shell)) return false;
            return shell.GetProperty((int)__VSSPROPID6.VSSPROPID_ShutdownStarted, out var v) == VSConstants.S_OK && v is bool b && b;
        }

        private static IVsWindowFrame? ActiveFrame()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!(Package.GetGlobalService(typeof(SVsShellMonitorSelection)) is IVsMonitorSelection mon)) return null;
            mon.GetCurrentElementValue((uint)VSConstants.VSSELELEMID.SEID_WindowFrame, out var value);
            return value as IVsWindowFrame;
        }

        /// <summary>Setting windowMode = "toggle": the explorer is not a tab that stays open; it hides when you open a file.</summary>
        private bool ToggleMode =>
            string.Equals(_host?.Current?.Config.Settings?.WindowMode, "toggle", StringComparison.OrdinalIgnoreCase);

        private void OpenFile(string path)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                VsShellUtilities.OpenDocument(this, path);
                if (ToggleMode) _tracker.ExplorerFrame?.Hide();
            }
            catch (Exception ex)
            {
                SetStatus("Could not open " + System.IO.Path.GetFileName(path) + ": " + ex.Message);
            }
        }

        private void OnKeyHintAccepted()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var error = KeyAssigner.Assign();
            if (error == null)
            {
                KeyAssigner.MarkOffered();
                if (_control != null) _control.KeyHintVisible = false;
                SetStatus("Ctrl+Alt+L now opens and leaves Solution Explorer Plus. The built-in one is still in the View menu.");
            }
            else
            {
                SetStatus("Could not assign Ctrl+Alt+L: " + error);
            }
        }

        private void OnKeyHintDismissed()
        {
            KeyAssigner.MarkOffered();
            if (_control != null) _control.KeyHintVisible = false;
        }

        private static void SetStatus(string text)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (Package.GetGlobalService(typeof(SVsStatusbar)) is IVsStatusbar bar) bar.SetText(text);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                if (_shell7 != null && _frameEventsCookie != 0) _shell7.UnadviseWindowFrameEvents(_frameEventsCookie);
                _host?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
