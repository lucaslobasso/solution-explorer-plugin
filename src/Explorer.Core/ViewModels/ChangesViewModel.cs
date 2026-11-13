using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using Explorer.Core.Git;
using Explorer.Core.Indexing;
using Explorer.Core.Model;

namespace Explorer.Core.ViewModels
{
    public enum ChangesMode { Uncommitted, Branch }

    /// <summary>Attached to every row of the Changes view so commands (diff, reveal) know what the row is.</summary>
    public sealed class ChangeTag
    {
        public GitRepository Repo { get; set; } = null!;
        public GitChangedFile Change { get; set; } = null!;
        public ChangesMode Mode { get; set; }
        /// <summary>The revision to compare the working file with: the common ancestor in branch mode, HEAD otherwise.</summary>
        public string LeftRevision { get; set; } = "HEAD";
    }

    /// <summary>
    /// The git Changes view (spec section 7): repositories on the left with their branch, the changed files of the
    /// selected one on the right. Every entry is a normal file row: open it, diff it, reveal it in the solution.
    /// Information only; nothing here stages, discards or commits.
    /// </summary>
    public sealed class ChangesViewModel : IExplorerView
    {
        private const int MaxFilesInUntrackedFolder = 500;
        private readonly Func<GitService?> _git;
        private readonly ChangesMode _mode;
        private int _activeColumn;

        public ChangesViewModel(string id, string title, ChangesMode mode, Func<GitService?> git)
        {
            Id = id; Title = title; _mode = mode; _git = git;
            Columns = new ObservableCollection<ColumnViewModel>();
            Build(null, null);
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        public event Action<string>? OpenFileRequested;

        public string Id { get; }
        public string Title { get; }
        public ObservableCollection<ColumnViewModel> Columns { get; }
        public ChangesMode Mode => _mode;

        public int ActiveColumn
        {
            get => _activeColumn;
            private set
            {
                if (_activeColumn != value)
                {
                    _activeColumn = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ActiveColumn)));
                }
                for (var i = 0; i < Columns.Count; i++) Columns[i].IsActive = i == _activeColumn;
            }
        }

        public ExplorerNode? CurrentNode => Columns.Count == 0 ? null : Columns[Math.Min(ActiveColumn, Columns.Count - 1)].Selected;
        public string FilterText => Columns.Count == 0 ? "" : Columns[Math.Min(ActiveColumn, Columns.Count - 1)].FilterText;
        public IReadOnlyList<ExplorerNode> Targets => Columns.Count == 0 ? new List<ExplorerNode>() : MarkSupport.Targets(Columns[Math.Min(ActiveColumn, Columns.Count - 1)]);

        // ---- building --------------------------------------------------------------------------

        /// <summary>Rebuild both columns, then restore the previous repository and file selection when they still exist.</summary>
        private void Build(string? keepRepoRoot, string? keepFilePath)
        {
            var git = _git();
            var repoNodes = new List<ExplorerNode>();
            if (git == null || git.Repositories.Count == 0)
            {
                repoNodes.Add(Info(git == null ? "Git was not found on this computer." : "No git repository found for this solution."));
            }
            else
            {
                foreach (var repo in git.Repositories)
                {
                    var node = ExplorerNode.SolutionFolder(RepoLabel(repo), new List<ExplorerNode>());
                    node.Tag = repo;
                    repoNodes.Add(node);
                }
            }

            var repoColumn = new ColumnViewModel(null, repoNodes, "Repositories");
            SetColumn(0, repoColumn);
            var idx = keepRepoRoot == null ? 0 : repoNodes.FindIndex(n => n.Tag is GitRepository r && string.Equals(r.Root, keepRepoRoot, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) idx = 0;
            repoColumn.SelectedIndex = repoNodes.Count > 0 ? idx : -1;
            BuildFiles(repoColumn.Selected, keepFilePath);
            ActiveColumn = Math.Min(ActiveColumn, Columns.Count - 1);
        }

        private string RepoLabel(GitRepository repo)
        {
            var s = repo.State?.Status;
            var sync = s == null || (s.Ahead == 0 && s.Behind == 0) ? "" : "  ↑" + s.Ahead + " ↓" + s.Behind;
            var count = _mode == ChangesMode.Uncommitted && repo.State != null ? "   (" + repo.State.Status.Files.Count + ")" : "";
            return repo.Name + "   " + repo.Branch + sync + count;
        }

        private void BuildFiles(ExplorerNode? repoNode, string? keepFilePath)
        {
            var git = _git();
            var items = new List<ExplorerNode>();
            var title = _mode == ChangesMode.Uncommitted ? "Uncommitted changes" : "Changes on this branch";

            if (repoNode?.Tag is GitRepository repo && git != null)
            {
                if (_mode == ChangesMode.Uncommitted)
                {
                    if (repo.State == null) items.Add(Info("Reading the repository…"));
                    else
                    {
                        foreach (var f in Expand(repo, repo.State.Status.Files)) items.Add(FileRow(repo, f, "HEAD"));
                        if (items.Count == 0) items.Add(Info("No uncommitted changes."));
                    }
                }
                else
                {
                    var cmp = git.CompareWithBase(repo);
                    if (cmp.Error != null) items.Add(Info(cmp.Error));
                    else
                    {
                        title = "Changes since " + cmp.BaseRef;
                        foreach (var f in Expand(repo, cmp.Files)) items.Add(FileRow(repo, f, cmp.MergeBase ?? "HEAD"));
                        if (items.Count == 0) items.Add(Info("Nothing differs from " + cmp.BaseRef + "."));
                    }
                }
            }
            else items.Add(Info(""));

            var col = new ColumnViewModel(null, items, title);
            SetColumn(1, col);
            var idx = keepFilePath == null ? -1 : items.FindIndex(n => string.Equals(n.FullPath, keepFilePath, StringComparison.OrdinalIgnoreCase));
            col.SelectedIndex = idx >= 0 ? idx : (items.Count > 0 && items[0].FullPath != null ? 0 : -1);
        }

        private ExplorerNode FileRow(GitRepository repo, GitChangedFile change, string leftRevision)
        {
            var full = Path.Combine(repo.Root, change.RelativePath.Replace('/', '\\'));
            var node = ExplorerNode.File(change.RelativePath, full);
            node.Badge = change.Letter;
            node.Tag = new ChangeTag { Repo = repo, Change = change, Mode = _mode, LeftRevision = leftRevision };
            return node;
        }

        private static ExplorerNode Info(string text) => ExplorerNode.File(text, null!);

        /// <summary>An untracked folder is one entry for git; list the files inside it so each can be opened.</summary>
        private static IEnumerable<GitChangedFile> Expand(GitRepository repo, IEnumerable<GitChangedFile> files)
        {
            var noise = new HashSet<string>(IndexBuilder.DefaultNoise, StringComparer.OrdinalIgnoreCase);
            foreach (var f in files.OrderBy(x => x.RelativePath, StringComparer.OrdinalIgnoreCase))
            {
                if (!f.IsUntrackedDirectory) { yield return f; continue; }
                var dir = Path.Combine(repo.Root, f.RelativePath.TrimEnd('/').Replace('/', '\\'));
                var count = 0;
                foreach (var file in SafeFiles(dir, noise))
                {
                    var rel = file.Substring(repo.Root.Length).TrimStart('\\').Replace('\\', '/');
                    yield return new GitChangedFile(rel, GitChangeKind.Untracked, false);
                    if (++count >= MaxFilesInUntrackedFolder) yield break;
                }
            }
        }

        private static IEnumerable<string> SafeFiles(string dir, HashSet<string> noise)
        {
            var stack = new Stack<string>();
            stack.Push(dir);
            while (stack.Count > 0)
            {
                var d = stack.Pop();
                string[] files, subs;
                try { files = Directory.GetFiles(d); subs = Directory.GetDirectories(d); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { continue; }
                foreach (var f in files) yield return f;
                foreach (var s in subs) if (!noise.Contains(Path.GetFileName(s))) stack.Push(s);
            }
        }

        private void SetColumn(int index, ColumnViewModel col)
        {
            if (index < Columns.Count) Columns[index] = col;
            else Columns.Add(col);
            col.IsActive = index == _activeColumn;
        }

        // ---- navigation ------------------------------------------------------------------------

        public void Select(int column, int index)
        {
            if (column < 0 || column >= Columns.Count) return;
            var col = Columns[column];
            if (index < 0 || index >= col.Items.Count) return;
            col.SelectedIndex = index;
            ActiveColumn = column;
            if (column == 0) BuildFiles(col.Selected, null);
        }

        public void MoveSelection(int delta)
        {
            var col = Columns[ActiveColumn];
            if (col.Items.Count == 0) return;
            var next = Math.Max(0, Math.Min(col.Items.Count - 1, (col.SelectedIndex < 0 ? 0 : col.SelectedIndex) + delta));
            Select(ActiveColumn, next);
        }

        public void MoveToStart() { if (Columns[ActiveColumn].Items.Count > 0) Select(ActiveColumn, 0); }
        public void MoveToEnd() { var c = Columns[ActiveColumn]; if (c.Items.Count > 0) Select(ActiveColumn, c.Items.Count - 1); }

        public void MoveRight()
        {
            if (ActiveColumn + 1 >= Columns.Count) return;
            var next = Columns[ActiveColumn + 1];
            if (next.Items.Count == 0 || next.Items.All(n => n.FullPath == null)) return;
            ActiveColumn++;
            Select(ActiveColumn, next.SelectedIndex >= 0 ? next.SelectedIndex : 0);
        }

        public void MoveLeft() { if (ActiveColumn > 0) ActiveColumn--; }

        public void Activate()
        {
            var node = CurrentNode;
            if (node == null) return;
            if (ActiveColumn == 0) { MoveRight(); return; }
            if (node.FullPath != null && File.Exists(node.FullPath)) OpenFileRequested?.Invoke(node.FullPath);
        }

        public void Activate(int column, int index)
        {
            Select(column, index);
            Activate();
        }

        public void SetFilter(string text)
        {
            var col = Columns[ActiveColumn];
            col.SetFilterText(text);
            if (col.SelectedIndex >= 0 && ActiveColumn == 0) Select(0, col.SelectedIndex);
        }

        public void Refresh()
        {
            var repoRoot = (Columns.Count > 0 ? Columns[0].Selected?.Tag as GitRepository : null)?.Root;
            var file = Columns.Count > 1 ? Columns[1].Selected?.FullPath : null;
            Build(repoRoot, file);
        }

        public bool Reveal(string fullPath)
        {
            var git = _git();
            var repo = git?.RepositoryFor(fullPath);
            if (repo == null) return false;
            var repoIdx = Columns[0].Items.ToList().FindIndex(n => ReferenceEquals(n.Tag, repo));
            if (repoIdx < 0) return false;
            Select(0, repoIdx);
            var fileIdx = Columns[1].Items.ToList().FindIndex(n => string.Equals(n.FullPath, fullPath, StringComparison.OrdinalIgnoreCase));
            if (fileIdx < 0) return false;
            Select(1, fileIdx);
            return true;
        }

        // ---- multi-select (marks apply to the files column) -------------------------------------

        public void ToggleMarkAndAdvance()
        {
            var col = Columns[ActiveColumn];
            col.ToggleMark(col.SelectedIndex);
            MoveSelection(1);
        }

        public void ExtendMark(int delta)
        {
            var col = Columns[ActiveColumn];
            if (col.SelectedIndex < 0) return;
            col.SetMarkRange(col.SelectedIndex, col.SelectedIndex, true);
            MoveSelection(delta);
            col.SetMarkRange(col.SelectedIndex, col.SelectedIndex, true);
        }

        public void MarkAll() => Columns[ActiveColumn].MarkAll();
        public void ClearMarks() { foreach (var c in Columns) c.ClearMarks(); }
    }
}
