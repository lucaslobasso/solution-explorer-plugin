using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Explorer.Core;
using Explorer.Core.Model;
using Explorer.Core.Operations;
using Explorer.Core.ViewModels;
using Explorer.Vsix.UI;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Threading;
using Task = System.Threading.Tasks.Task;

namespace Explorer.Vsix.Shell
{
    /// <summary>
    /// Carries out the explorer's file commands (spec section 5): fast create, multi-select copy/cut/paste/delete with
    /// confirmation, rename. The planning is in the core; this adds the prompts, dialogs and Visual Studio services.
    /// </summary>
    internal sealed class OperationsController
    {
        private readonly ExplorerControl _control;
        private readonly Func<ExplorerSession?> _session;
        private readonly IProjectSync _sync;
        private readonly IRecycleBin _bin;
        private readonly Action<string> _status;
        private readonly Action<string> _open;
        private ClipboardMode _clipMode;
        private List<string> _clipPaths = new List<string>();

        private readonly JoinableTaskFactory _jtf;

        private readonly IServiceProvider _pane;

        public OperationsController(JoinableTaskFactory jtf, IServiceProvider pane, ExplorerControl control, Func<ExplorerSession?> session,
            IProjectSync sync, IRecycleBin bin, Action<string> status, Action<string> openFile)
        {
            _jtf = jtf; _pane = pane; _control = control; _session = session; _sync = sync; _bin = bin; _status = status; _open = openFile;
            DiffOpener.CleanOld();
        }

        public void Execute(ExplorerCommand command)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (_session() == null || _control.ActiveView == null) { _status("Open a solution first."); return; }
            try
            {
                switch (command)
                {
                    case ExplorerCommand.NewFile: NewItem(false); break;
                    case ExplorerCommand.NewFolder: NewItem(true); break;
                    case ExplorerCommand.Rename: Rename(); break;
                    case ExplorerCommand.Delete: Delete(); break;
                    case ExplorerCommand.Copy: Remember(ClipboardMode.Copy); break;
                    case ExplorerCommand.Cut: Remember(ClipboardMode.Cut); break;
                    case ExplorerCommand.Paste: Paste(); break;
                    case ExplorerCommand.OpenDiff: OpenDiff(); break;
                    case ExplorerCommand.RevealInSolution: RevealInSolution(); break;
                    case ExplorerCommand.ShowMenu: ShowVsMenu(); break;
                    case ExplorerCommand.TogglePin: TogglePin(); break;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException)
            {
                _status("That did not work: " + ex.Message);
            }
        }

        // ---- helpers ---------------------------------------------------------------------------

        /// <summary>The folder a new item or a paste goes into: the selected folder/project, or the folder of the selected file.</summary>
        private static string? DirectoryFor(ExplorerNode? node)
        {
            if (node == null) return null;
            switch (node.Kind)
            {
                case NodeKind.Folder:
                case NodeKind.Project: return node.ContentDirectory;
                case NodeKind.File: return node.FullPath == null ? null : Path.GetDirectoryName(node.FullPath);
                default: return null;
            }
        }

        private ProjectInfo? ProjectFor(string path)
        {
            var session = _session();
            var owner = session?.Solution.Projects
                .Where(p => p.ContentDirectory != null && (path.TrimEnd('\\') + "\\").StartsWith(p.ContentDirectory.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(p => p.ContentDirectory!.Length).FirstOrDefault();
            return owner?.FullPath == null ? null : ProjectInfo.Read(owner.FullPath);
        }

        private string Short(string path)
        {
            var root = _session()?.Solution.Directory ?? "";
            return !string.IsNullOrEmpty(root) && path.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                ? path.Substring(root.Length).TrimStart('\\') : path;
        }

        private void Refresh(string? revealPath = null)
        {
            var view = _control.ActiveView;
            if (view == null) return;
            view.ClearMarks();
            view.Refresh();
            if (revealPath != null) view.Reveal(revealPath);
        }

        // ---- git: diff and reveal --------------------------------------------------------------

        /// <summary>
        /// Opens the file's diff in Visual Studio's own diff window: against HEAD normally, against the common ancestor with
        /// the base branch in the branch Changes view. The Changes view row has the answer in its tag; other rows use HEAD.
        /// </summary>
        private void OpenDiff()
        {
            var node = _control.ActiveView!.CurrentNode;
            if (node?.FullPath == null || node.Kind != NodeKind.File) { _status("Select a file to see its diff."); return; }
            var git = _session()?.Git;
            var tag = node.Tag as ChangeTag;
            var repo = tag?.Repo ?? git?.RepositoryFor(node.FullPath);
            if (git == null || repo == null) { _status("This file is not in a git repository."); return; }

            var path = node.FullPath;
            var revision = tag?.LeftRevision ?? "HEAD";
            var relative = path.Substring(repo.Root.TrimEnd('\\').Length).TrimStart('\\').Replace('\\', '/');
            var leftRelative = tag?.Change.OldPath ?? relative;     // for a rename, the old name is what existed on the left

            _jtf.RunAsync(async () =>
            {
                await TaskScheduler.Default;
                var folder = Path.Combine(DiffOpener.TempRoot, Guid.NewGuid().ToString("N"));
                var left = git.ExtractAtRevision(repo, revision, leftRelative, folder);
                await _jtf.SwitchToMainThreadAsync();

                var isNew = left == null;                           // the file did not exist at that revision
                left = left ?? DiffOpener.EmptyFile(path);
                var exists = File.Exists(path);
                var right = exists ? path : DiffOpener.EmptyFile(path);
                var name = Path.GetFileName(path);
                DiffOpener.Open(left, right, name + (isNew ? " (new)" : !exists ? " (deleted)" : ""),
                    isNew ? "(not in " + revision + ")" : name + " @ " + revision,
                    exists ? name + " (working copy)" : "(deleted)");
            }).FileAndForget("explorer/diff");
        }

        /// <summary>Visual Studio's own right-click menu for the current row (spike result recorded in docs/decisions.md).</summary>
        private void ShowVsMenu()
        {
            var node = _control.ActiveView!.CurrentNode;
            if (node == null) return;
            var p = _control.MenuScreenPoint;
            var result = VsContextMenu.Show(_pane, node, _session()!.Solution.Projects, (int)p.X, (int)p.Y);
            LastMenuResult = result;
            if (!result.Shown && result.Problem != null) _status(result.Problem);
        }

        /// <summary>What the last menu attempt did (read by the debug self-test).</summary>
        internal static VsContextMenu.Result? LastMenuResult;

        /// <summary>Ctrl+P: pin or unpin the marked rows (files and folders) so they show up in the Pinned view.</summary>
        private void TogglePin()
        {
            var session = _session()!;
            var paths = _control.ActiveView!.Targets
                .Where(n => (n.Kind == NodeKind.File || n.Kind == NodeKind.Folder) && n.FullPath != null)
                .Select(n => n.FullPath!).ToList();
            if (paths.Count == 0) { _status("Select files or folders to pin."); return; }
            var pinned = 0; var unpinned = 0;
            foreach (var p in paths) { if (session.State.TogglePin(p)) pinned++; else unpinned++; }
            foreach (var v in session.Views.Where(v => v.Id == "pinned")) v.Refresh();
            _status((pinned > 0 ? "Pinned " + pinned + " item(s)" : "") + (pinned > 0 && unpinned > 0 ? ", " : "") + (unpinned > 0 ? "Unpinned " + unpinned + " item(s)" : "") + ". See the Pinned view.");
        }

        private void RevealInSolution()
        {
            var node = _control.ActiveView!.CurrentNode;
            if (node?.FullPath == null || node.Kind != NodeKind.File) { _status("Select a file first."); return; }
            if (!_control.RevealInSolutionView(node.FullPath))
                _status(Path.GetFileName(node.FullPath) + " is not part of a solution view.");
        }

        // ---- new file / folder -----------------------------------------------------------------

        private void NewItem(bool folder)
        {
            var view = _control.ActiveView!;
            var dir = DirectoryFor(view.CurrentNode);
            if (dir == null) { _status("Select a project or folder first."); return; }
            var project = ProjectFor(dir);
            var rules = _session()!.Rules;

            _control.ShowPrompt(
                (folder ? "New folder in " : "New file in ") + Short(dir),
                "", 0, 0,
                text => NewItemPlanner.Plan(dir, text, folder, project, rules).Error,
                text =>
                {
                    var plan = NewItemPlanner.Plan(dir, text, folder, project, rules);
                    var result = FileOperations.ApplyCreate(plan, _sync);
                    if (!result.Success) { _status("Could not create it: " + string.Join("; ", result.Failed)); return; }
                    Refresh(plan.Path);
                    if (!folder) _open(plan.Path);
                    _status("Created " + Short(plan.Path));
                });
        }

        // ---- rename ----------------------------------------------------------------------------

        private void Rename()
        {
            var node = _control.ActiveView!.CurrentNode;
            if (node == null || node.FullPath == null || (node.Kind != NodeKind.File && node.Kind != NodeKind.Folder))
            {
                _status("Only files and folders can be renamed here.");
                return;
            }
            var path = node.FullPath;
            var oldName = Path.GetFileName(path);
            var rules = _session()!.Rules;

            // Smart rename: preselect only the custom part (Customer in ICustomerService.cs), not the prefix, suffix or extension.
            int start = 0, length = oldName.Length;
            if (node.Kind == NodeKind.File)
            {
                var match = rules.Match(oldName);
                if (match != null) { start = match.Value.NameStart; length = match.Value.NameLength; }
                else { var stem = Path.GetFileNameWithoutExtension(oldName); length = stem.Length; }
            }

            _control.ShowPrompt("Rename", oldName, start, length,
                text => ValidateName(text, path, oldName),
                text => DoRename(node, path, text));
        }

        private static string? ValidateName(string text, string oldPath, string oldName)
        {
            text = text.Trim();
            if (text.Length == 0) return "Type a name.";
            if (text.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return "That name has characters that cannot be used.";
            if (string.Equals(text, oldName, StringComparison.Ordinal)) return null;
            var target = Path.Combine(Path.GetDirectoryName(oldPath) ?? "", text);
            if ((File.Exists(target) || Directory.Exists(target)) && !string.Equals(target, oldPath, StringComparison.OrdinalIgnoreCase))
                return "\"" + text + "\" already exists.";
            return null;
        }

        private void DoRename(ExplorerNode node, string oldPath, string newName)
        {
            newName = newName.Trim();
            if (string.Equals(newName, Path.GetFileName(oldPath), StringComparison.Ordinal)) return;
            _jtf.RunAsync(() => RenameFlowAsync(node.Kind == NodeKind.Folder, oldPath, newName)).FileAndForget("explorer/rename");
        }

        private async Task RenameFlowAsync(bool isDir, string oldPath, string newName)
        {
            await _jtf.SwitchToMainThreadAsync();
            var session = _session();
            if (session == null) return;
            var oldName = Path.GetFileName(oldPath);

            // Linked rename (optional): propose the related files, let the user choose and fix names first.
            var proposals = new List<RenameProposal>();
            if (!isDir && session.Config.Settings?.LinkedRename != false && session.IndexReady)
                proposals = LinkedRenamePlanner.Plan(session.Index, session.Rules, oldPath, oldName, newName);

            var applyOthers = false;
            if (proposals.Count > 0)
            {
                var choice = LinkedRenameDialog.Show(oldName, newName, proposals);
                if (choice == LinkedRenameChoice.Cancel) return;
                applyOthers = choice == LinkedRenameChoice.RenameSelected;
            }

            var failures = new List<string>();
            var done = 0;
            var mainNewPath = Path.Combine(Path.GetDirectoryName(oldPath) ?? "", newName);
            if (await RenameOneAsync(oldPath, newName, isDir, failures)) done++;
            else { _status("Could not rename " + oldName + ": " + string.Join("; ", failures)); return; }

            if (applyOthers)
            {
                foreach (var p in proposals.Where(p => p.Selected && p.Conflict == null && p.NewName.Length > 0 && p.NewName != p.OldName))
                {
                    var problem = ValidateName(p.NewName, p.OldPath, p.OldName);
                    if (problem != null) { failures.Add(p.OldName + ": " + problem); continue; }
                    if (await RenameOneAsync(p.OldPath, p.NewName, p.IsFolder, failures)) done++;
                }
            }

            Refresh(mainNewPath);
            _status(failures.Count == 0
                ? "Renamed " + done + " item(s)."
                : "Renamed " + done + " item(s); " + failures.Count + " could not be renamed: " + string.Join("; ", failures));
        }

        /// <summary>C# files go through Visual Studio's refactoring (type and references follow); everything else is renamed on disk.</summary>
        private async Task<bool> RenameOneAsync(string path, string newName, bool isDir, List<string> failures)
        {
            var newPath = Path.Combine(Path.GetDirectoryName(path.TrimEnd('\\')) ?? "", newName);
            try
            {
                if (!isDir && path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && newName.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                    && await RoslynRenamer.TryRenameAsync(path, newName, CancellationToken.None))
                    return true;

                await _jtf.SwitchToMainThreadAsync();
                if (isDir) Directory.Move(path, newPath); else File.Move(path, newPath);
                _sync.OnChanged(new[]
                {
                    new FileChange(path, FileChangeKind.Removed, isDir),
                    new FileChange(newPath, FileChangeKind.Added, isDir),
                });
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                failures.Add(Path.GetFileName(path) + ": " + ex.Message);
                return false;
            }
        }

        // ---- delete ----------------------------------------------------------------------------

        private void Delete()
        {
            var targets = _control.ActiveView!.Targets;
            var plan = FileOperations.PlanDelete(targets);
            if (plan.IsEmpty)
            {
                _status(plan.Rejected.Count > 0 ? plan.Rejected[0] : "Nothing to delete.");
                return;
            }

            var lines = plan.Items.Select(i => Short(i.Path) + (i.IsDirectory ? "  (folder and everything in it)" : "")).ToList();
            lines.AddRange(plan.Rejected.Select(r => "Skipped: " + r));
            var heading = "Delete " + (plan.Items.Count == 1 ? "this item" : plan.Items.Count + " items") + "? It goes to the Recycle Bin.";
            if (!ConfirmDialog.Show("Delete", heading, lines, "Delete")) return;

            var result = FileOperations.ApplyDelete(plan, _bin, _sync);
            Refresh();
            _status(result.Success ? "Deleted " + result.Done.Count + " item(s) to the Recycle Bin." : "Some items could not be deleted: " + string.Join("; ", result.Failed));
        }

        // ---- copy / cut / paste ----------------------------------------------------------------

        private void Remember(ClipboardMode mode)
        {
            var paths = _control.ActiveView!.Targets
                .Where(n => (n.Kind == NodeKind.File || n.Kind == NodeKind.Folder) && n.FullPath != null)
                .Select(n => n.FullPath!).ToList();
            if (paths.Count == 0) { _status("Select files or folders first."); return; }
            _clipMode = mode;
            _clipPaths = paths;
            _control.ActiveView!.ClearMarks();
            _status((mode == ClipboardMode.Copy ? "Copied " : "Cut ") + paths.Count + " item(s). Paste into a folder with Ctrl+V.");
        }

        private void Paste()
        {
            if (_clipPaths.Count == 0) { _status("Nothing to paste. Copy or cut something first."); return; }
            var dir = DirectoryFor(_control.ActiveView!.CurrentNode);
            if (dir == null) { _status("Select the folder to paste into."); return; }

            var plan = FileOperations.PlanPaste(_clipMode, _clipPaths, dir);
            if (plan.IsEmpty)
            {
                _status(plan.Skipped.Count > 0 ? plan.Skipped[0] : "Nothing to paste.");
                return;
            }

            var verb = _clipMode == ClipboardMode.Copy ? "Copy" : "Move";
            var lines = plan.Items.Select(i => Short(i.Source) + "   →   " + Path.GetFileName(i.Target) + (i.Renamed ? "   (renamed: that name is taken)" : "")).ToList();
            lines.AddRange(plan.Skipped.Select(s => "Skipped: " + s));
            var heading = verb + " " + (plan.Items.Count == 1 ? "this item" : plan.Items.Count + " items") + " to " + Short(dir) + "?";
            if (!ConfirmDialog.Show(verb, heading, lines, verb)) return;

            var result = FileOperations.ApplyPaste(plan, _sync);
            if (_clipMode == ClipboardMode.Cut && result.Success) _clipPaths.Clear();
            Refresh(result.Done.FirstOrDefault());
            _status(result.Success ? (verb == "Copy" ? "Copied " : "Moved ") + result.Done.Count + " item(s)." : "Some items could not be pasted: " + string.Join("; ", result.Failed));
        }
    }
}
