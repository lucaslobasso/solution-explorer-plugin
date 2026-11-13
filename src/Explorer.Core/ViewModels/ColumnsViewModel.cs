using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using Explorer.Core.Model;

namespace Explorer.Core.ViewModels
{
    /// <summary>
    /// Finder-style navigation (spec section 4): each column lists the children of the selection in the
    /// previous one. Pure logic, no WPF, so it is unit-tested and reusable by a VS Code port.
    /// </summary>
    public sealed class ColumnsViewModel : IExplorerView
    {
        private IReadOnlyList<ExplorerNode> _roots;
        private readonly IReadOnlyList<ExplorerNode> _projects;
        private int _activeColumn;

        private readonly Func<string, bool, string?>? _badge;
        private readonly Func<IReadOnlyList<ExplorerNode>>? _rootsProvider;

        /// <param name="rootsProvider">When set, the first column is re-read from it on every refresh (the Pinned view uses this).</param>
        public ColumnsViewModel(IReadOnlyList<ExplorerNode> roots, IReadOnlyList<ExplorerNode>? projects = null,
            string id = "solution", string title = "Solution", Func<string, bool, string?>? badge = null,
            Func<IReadOnlyList<ExplorerNode>>? rootsProvider = null)
        {
            _rootsProvider = rootsProvider;
            _roots = rootsProvider != null ? rootsProvider() : roots;
            _projects = projects ?? new List<ExplorerNode>();
            _badge = badge;
            Id = id; Title = title;
            ApplySolutionBadges();
            Columns = new ObservableCollection<ColumnViewModel> { new ColumnViewModel(null, _roots) };
            if (_roots.Count > 0) Select(0, 0);
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        public event Action<string>? OpenFileRequested;

        public string Id { get; }
        public string Title { get; }
        public ObservableCollection<ColumnViewModel> Columns { get; }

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

        public ExplorerNode? CurrentNode => Columns[ActiveColumn].Selected;
        public string FilterText => Columns[ActiveColumn].FilterText;

        /// <summary>Select an item (used by keyboard and mouse) and rebuild the columns to its right.</summary>
        public void Select(int column, int index)
        {
            if (column < 0 || column >= Columns.Count) return;
            var col = Columns[column];
            if (index < 0 || index >= col.Items.Count) return;

            col.SelectedIndex = index;
            ActiveColumn = column;
            TrimAfter(column);
            var node = col.Items[index];
            if (node.IsContainer)
            {
                var kids = node.GetChildren();
                if (kids.Count > 0) Columns.Add(new ColumnViewModel(node, kids));
            }
        }

        public void MoveSelection(int delta)
        {
            var col = Columns[ActiveColumn];
            if (col.Items.Count == 0) return;
            var next = Math.Max(0, Math.Min(col.Items.Count - 1, (col.SelectedIndex < 0 ? 0 : col.SelectedIndex) + delta));
            Select(ActiveColumn, next);
        }

        public void MoveToStart() { var c = Columns[ActiveColumn]; if (c.Items.Count > 0) Select(ActiveColumn, 0); }
        public void MoveToEnd() { var c = Columns[ActiveColumn]; if (c.Items.Count > 0) Select(ActiveColumn, c.Items.Count - 1); }

        /// <summary>Go into the next column (arrow right). Files have no next column.</summary>
        public void MoveRight()
        {
            if (ActiveColumn + 1 >= Columns.Count) return;
            var next = Columns[ActiveColumn + 1];
            if (next.Items.Count == 0) return;
            ActiveColumn++;
            Select(ActiveColumn, next.SelectedIndex >= 0 ? next.SelectedIndex : 0);
        }

        /// <summary>Go back to the previous column (arrow left). The columns to the right stay visible.</summary>
        public void MoveLeft()
        {
            if (ActiveColumn > 0) ActiveColumn--;
        }

        /// <summary>Enter: open a file, or go into a folder.</summary>
        public void Activate()
        {
            var node = CurrentNode;
            if (node == null) return;
            if (node.Kind == NodeKind.File && node.FullPath != null) OpenFileRequested?.Invoke(node.FullPath);
            else MoveRight();
        }

        public void Activate(int column, int index)
        {
            Select(column, index);
            Activate();
        }

        public IReadOnlyList<ExplorerNode> Targets => MarkSupport.Targets(Columns[ActiveColumn]);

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

        /// <summary>Narrow the active column to rows whose name fuzzy-matches the text. "" removes the filter.</summary>
        public void SetFilter(string text)
        {
            var col = Columns[ActiveColumn];
            col.SetFilterText(text);
            if (col.SelectedIndex >= 0) Select(ActiveColumn, col.SelectedIndex);
            else TrimAfter(ActiveColumn);
        }

        /// <summary>
        /// Re-read the listings from disk, keeping the current path of selections where it still exists.
        /// Called after files change on disk.
        /// </summary>
        /// <summary>Projects get the git marker of their folder; a solution folder shows a dot when anything inside has one.</summary>
        private void ApplySolutionBadges()
        {
            if (_badge == null) return;
            foreach (var r in _roots) r.Badge = ComputeBadge(r);
        }

        private string? ComputeBadge(ExplorerNode node)
        {
            if (node.Kind == NodeKind.Project) return node.ContentDirectory == null ? null : _badge!(node.ContentDirectory, true);
            if (node.Kind != NodeKind.SolutionFolder) return node.Badge;
            var any = false;
            foreach (var child in node.GetChildren())
            {
                child.Badge = ComputeBadge(child);
                if (child.Badge != null) any = true;
            }
            return any ? "•" : null;
        }

        public void Refresh()
        {
            if (_rootsProvider != null) _roots = _rootsProvider();
            ApplySolutionBadges();
            var selectedNames = Columns.Select(c => c.Selected?.Name).ToList();
            var filters = Columns.Select(c => c.FilterText).ToList();
            var active = ActiveColumn;

            Columns[0].SourceItems = _roots;
            var column = 0;
            ExplorerNode? node;
            while (true)
            {
                var col = Columns[column];
                var name = selectedNames[column];
                var idx = name == null ? -1 : IndexOf(col.Items, name);
                col.SelectedIndex = idx;
                node = idx >= 0 ? col.Items[idx] : null;
                if (node == null || !node.IsContainer || column + 1 >= Columns.Count) break;

                node.Invalidate();
                var next = Columns[column + 1];
                next.Owner = node;
                next.SourceItems = node.GetChildren();
                column++;
            }

            // Drop columns whose owner vanished; add a trailing column if the selection is now a container.
            TrimAfter(column);
            if (node != null && node.IsContainer && Columns.Count == column + 1)
            {
                node.Invalidate();
                var kids = node.GetChildren();
                if (kids.Count > 0) Columns.Add(new ColumnViewModel(node, kids));
            }
            ActiveColumn = Math.Min(active, Columns.Count - 1);
        }

        /// <summary>Select a file anywhere in the solution (the "reveal current file" command).</summary>
        public bool Reveal(string fullPath)
        {
            if (string.IsNullOrEmpty(fullPath)) return false;
            var project = _projects
                .Where(p => p.ContentDirectory != null && IsUnder(fullPath, p.ContentDirectory))
                .OrderByDescending(p => p.ContentDirectory!.Length).FirstOrDefault();
            if (project == null) return false;

            // Chain of nodes from the top level down to the file.
            var chain = new List<ExplorerNode>();
            for (var n = project; n != null; n = n.Parent) chain.Insert(0, n);

            var relative = fullPath.Substring(project.ContentDirectory!.TrimEnd('\\').Length).Trim('\\', '/');
            var current = project;
            foreach (var segment in relative.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries))
            {
                current.Invalidate();
                var next = current.GetChildren().FirstOrDefault(c => string.Equals(c.Name, segment, StringComparison.OrdinalIgnoreCase));
                if (next == null) return false;
                chain.Add(next);
                current = next;
            }

            // Clear filters so the target is visible, then walk down the columns.
            foreach (var c in Columns) if (c.FilterText.Length > 0) c.SetFilterText("");
            for (var i = 0; i < chain.Count; i++)
            {
                if (i >= Columns.Count) return false;
                var idx = Columns[i].Items.IndexOfNode(chain[i]);
                if (idx < 0) idx = IndexOf(Columns[i].Items, chain[i].Name);
                if (idx < 0) return false;
                Select(i, idx);
            }
            ActiveColumn = chain.Count - 1;
            return true;
        }

        private static bool IsUnder(string path, string dir) =>
            path.StartsWith(dir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

        private static int IndexOf(IReadOnlyList<ExplorerNode> items, string name)
        {
            for (var i = 0; i < items.Count; i++)
                if (string.Equals(items[i].Name, name, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        private void TrimAfter(int column)
        {
            while (Columns.Count > column + 1) Columns.RemoveAt(Columns.Count - 1);
        }
    }
}
