using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using Explorer.Core.Config;
using Explorer.Core.Model;
using Explorer.Core.Rules;

namespace Explorer.Core.ViewModels
{
    /// <summary>
    /// A view of independent lists next to each other (spec section 4), e.g. controllers | views | js. Each column
    /// is bound to a project and folder with include/exclude globs and lists the matching files, recursively.
    /// With "linked" set, selecting a row relates rows in the other columns by name rules (spec "Linked selection").
    /// </summary>
    public sealed class SideBySideViewModel : IExplorerView
    {
        /// <summary>Safety cap per column so a huge folder cannot balloon memory.</summary>
        public const int MaxItemsPerColumn = 5000;

        private readonly ViewConfig _view;
        private readonly SolutionModel _solution;
        private readonly NameRuleSet _rules;
        private readonly HashSet<string> _noise;
        private int _activeColumn;
        private bool _linking;

        private readonly Func<string, bool, string?>? _badge;

        public SideBySideViewModel(ViewConfig view, SolutionModel solution, NameRuleSet rules, IEnumerable<string> defaultNoise,
            Func<string, bool, string?>? badge = null)
        {
            _view = view; _solution = solution; _rules = rules; _badge = badge;
            _noise = new HashSet<string>(view.Noise ?? defaultNoise, StringComparer.OrdinalIgnoreCase);
            Id = view.Id;
            Title = view.Title ?? view.Id;
            Columns = new ObservableCollection<ColumnViewModel>();
            foreach (var c in (view.Columns ?? new List<ColumnConfig>()).Where(c => !string.Equals(c.Type, "drill", StringComparison.OrdinalIgnoreCase)))
            {
                var col = new ColumnViewModel(null, Enumerate(c), c.Title ?? c.Bind?.Project ?? "");
                Columns.Add(col);
                _definitions.Add(c);
            }
            var first = Columns.FirstOrDefault(c => c.Items.Count > 0);
            if (first != null) { _activeColumn = Columns.IndexOf(first); Select(_activeColumn, 0); }
            else if (Columns.Count > 0) ActiveColumn = 0;
        }

        private readonly List<ColumnConfig> _definitions = new List<ColumnConfig>();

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

        public ExplorerNode? CurrentNode => Columns.Count == 0 ? null : Columns[ActiveColumn].Selected;
        public string FilterText => Columns.Count == 0 ? "" : Columns[ActiveColumn].FilterText;

        // ---- listing --------------------------------------------------------------------------

        private IReadOnlyList<ExplorerNode> Enumerate(ColumnConfig column)
        {
            var bind = column.Bind ?? new BindConfig();
            var result = new List<ExplorerNode>();
            foreach (var baseDir in ResolveBaseDirectories(bind))
            {
                var bound = string.IsNullOrEmpty(bind.Path) ? baseDir : Path.Combine(baseDir, bind.Path!.Replace('/', '\\'));
                if (!Directory.Exists(bound)) continue;
                Walk(bound, bound, baseDir, bind, result);
                if (result.Count >= MaxItemsPerColumn) break;
            }
            result.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            return result;
        }

        private void Walk(string dir, string bound, string baseDir, BindConfig bind, List<ExplorerNode> into)
        {
            if (into.Count >= MaxItemsPerColumn) return;
            try
            {
                foreach (var file in Directory.EnumerateFiles(dir))
                {
                    var display = Rel(bound, file);
                    var project = Rel(baseDir, file);
                    if (!Included(bind, project, display)) continue;
                    var node = ExplorerNode.File(display, file);
                    node.RelativePath = project;
                    node.Badge = _badge?.Invoke(file, false);
                    into.Add(node);
                    if (into.Count >= MaxItemsPerColumn) return;
                }
                foreach (var sub in Directory.EnumerateDirectories(dir))
                {
                    if (_noise.Contains(Path.GetFileName(sub))) continue;
                    Walk(sub, bound, baseDir, bind, into);
                }
            }
            catch (UnauthorizedAccessException) { }
            catch (DirectoryNotFoundException) { }
            catch (IOException) { }
        }

        private static string Rel(string root, string full) =>
            full.Substring(root.TrimEnd('\\').Length).TrimStart('\\').Replace('\\', '/');

        private static bool Included(BindConfig bind, string projectRelative, string boundRelative)
        {
            if (bind.Include != null && bind.Include.Count > 0 && !bind.Include.Any(p => GlobMatcher.IsMatch(p, boundRelative))) return false;
            if (bind.Exclude != null && bind.Exclude.Any(p => GlobMatcher.IsMatch(p, boundRelative))) return false;
            return true;
        }

        private IEnumerable<string> ResolveBaseDirectories(BindConfig bind)
        {
            IEnumerable<ExplorerNode> projects = _solution.Projects;
            if (!string.IsNullOrEmpty(bind.SolutionFolder))
            {
                var folder = FindSolutionFolder(_solution.Roots, bind.SolutionFolder!);
                projects = folder == null ? Enumerable.Empty<ExplorerNode>() : ProjectsUnder(folder);
            }
            if (!string.IsNullOrEmpty(bind.Project))
                projects = projects.Where(p => GlobMatcher.IsMatch(bind.Project!, p.Name));

            if (string.IsNullOrEmpty(bind.Project) && string.IsNullOrEmpty(bind.SolutionFolder))
                return new[] { _solution.Directory };

            return projects.Select(p => p.ContentDirectory).Where(d => !string.IsNullOrEmpty(d)).Select(d => d!).Distinct(StringComparer.OrdinalIgnoreCase);
        }

        private static ExplorerNode? FindSolutionFolder(IEnumerable<ExplorerNode> nodes, string name)
        {
            foreach (var n in nodes)
            {
                if (n.Kind != NodeKind.SolutionFolder) continue;
                if (string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase)) return n;
                var inner = FindSolutionFolder(n.GetChildren(), name);
                if (inner != null) return inner;
            }
            return null;
        }

        private static IEnumerable<ExplorerNode> ProjectsUnder(ExplorerNode folder)
        {
            foreach (var c in folder.GetChildren())
            {
                if (c.Kind == NodeKind.Project) yield return c;
                else if (c.Kind == NodeKind.SolutionFolder) foreach (var p in ProjectsUnder(c)) yield return p;
            }
        }

        // ---- navigation -----------------------------------------------------------------------

        public void Select(int column, int index)
        {
            if (column < 0 || column >= Columns.Count) return;
            var col = Columns[column];
            if (index < 0 || index >= col.Items.Count) return;
            col.SelectedIndex = index;
            ActiveColumn = column;
            UpdateLinks(column);
        }

        public void MoveSelection(int delta)
        {
            if (Columns.Count == 0) return;
            var col = Columns[ActiveColumn];
            if (col.Items.Count == 0) return;
            var next = Math.Max(0, Math.Min(col.Items.Count - 1, (col.SelectedIndex < 0 ? 0 : col.SelectedIndex) + delta));
            Select(ActiveColumn, next);
        }

        public void MoveToStart() { if (Columns.Count > 0 && Columns[ActiveColumn].Items.Count > 0) Select(ActiveColumn, 0); }
        public void MoveToEnd() { if (Columns.Count > 0 && Columns[ActiveColumn].Items.Count > 0) Select(ActiveColumn, Columns[ActiveColumn].Items.Count - 1); }

        /// <summary>Move to the next non-empty column to the right.</summary>
        public void MoveRight() => Hop(+1);
        public void MoveLeft() => Hop(-1);

        private void Hop(int dir)
        {
            for (var i = ActiveColumn + dir; i >= 0 && i < Columns.Count; i += dir)
            {
                if (Columns[i].Items.Count == 0) continue;
                var idx = Columns[i].SelectedIndex >= 0 ? Columns[i].SelectedIndex : 0;
                ActiveColumn = i;
                Select(i, idx);
                return;
            }
        }

        public void Activate()
        {
            var node = CurrentNode;
            if (node?.FullPath != null && node.Kind == NodeKind.File) OpenFileRequested?.Invoke(node.FullPath);
        }

        public void Activate(int column, int index)
        {
            Select(column, index);
            Activate();
        }

        public IReadOnlyList<ExplorerNode> Targets => Columns.Count == 0 ? new List<ExplorerNode>() : MarkSupport.Targets(Columns[ActiveColumn]);

        public void ToggleMarkAndAdvance()
        {
            if (Columns.Count == 0) return;
            var col = Columns[ActiveColumn];
            col.ToggleMark(col.SelectedIndex);
            MoveSelection(1);
        }

        public void ExtendMark(int delta)
        {
            if (Columns.Count == 0) return;
            var col = Columns[ActiveColumn];
            if (col.SelectedIndex < 0) return;
            col.SetMarkRange(col.SelectedIndex, col.SelectedIndex, true);
            MoveSelection(delta);
            col.SetMarkRange(col.SelectedIndex, col.SelectedIndex, true);
        }

        public void MarkAll() { if (Columns.Count > 0) Columns[ActiveColumn].MarkAll(); }
        public void ClearMarks() { foreach (var c in Columns) c.ClearMarks(); }

        public void SetFilter(string text)
        {
            if (Columns.Count == 0) return;
            var col = Columns[ActiveColumn];
            col.SetFilterText(text);
            if (col.SelectedIndex >= 0) Select(ActiveColumn, col.SelectedIndex);
        }

        public void Refresh()
        {
            var selected = Columns.Select(c => c.Selected?.FullPath).ToList();
            for (var i = 0; i < Columns.Count; i++)
            {
                var items = Enumerate(_definitions[i]);
                Columns[i].SourceItems = items;
                var path = selected[i];
                var idx = path == null ? -1 : IndexByPath(Columns[i].Items, path);
                if (idx >= 0) Columns[i].SelectedIndex = idx;
            }
            if (Columns.Count > 0) UpdateLinks(Math.Min(ActiveColumn, Columns.Count - 1));
        }

        public bool Reveal(string fullPath)
        {
            for (var i = 0; i < Columns.Count; i++)
            {
                var col = Columns[i];
                if (col.FilterText.Length > 0) col.SetFilterText("");
                var idx = IndexByPath(col.Items, fullPath);
                if (idx < 0) continue;
                Select(i, idx);
                return true;
            }
            return false;
        }

        private static int IndexByPath(IReadOnlyList<ExplorerNode> items, string path)
        {
            for (var i = 0; i < items.Count; i++)
                if (string.Equals(items[i].FullPath, path, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        // ---- linked selection -----------------------------------------------------------------

        private void UpdateLinks(int fromColumn)
        {
            var linked = _view.Linked;
            if (linked == null || string.IsNullOrEmpty(linked.Group) || !_rules.HasGroup(linked.Group) || _linking) return;
            _linking = true;
            try
            {
                var filterMode = string.Equals(linked.Mode, "filter", StringComparison.OrdinalIgnoreCase);
                var current = Columns[fromColumn].Selected;
                var match = current?.RelativePath == null ? null : _rules.Match(current.RelativePath);
                var related = match != null && _rules.IsRoleInGroup(linked.Group, match.Value.RoleId);

                for (var i = 0; i < Columns.Count; i++)
                {
                    var col = Columns[i];
                    var hits = new HashSet<ExplorerNode>();
                    foreach (var n in col.SourceItems)
                    {
                        var isHit = related && i != fromColumn && n.RelativePath != null &&
                                    _rules.AreLinked(linked.Group, current!.RelativePath!, n.RelativePath);
                        n.IsLinked = isHit;
                        if (isHit) hits.Add(n);
                    }
                    if (i == fromColumn) { col.SetLinkFilter(null); continue; }

                    if (filterMode && related) col.SetLinkFilter(hits);
                    else col.SetLinkFilter(null);

                    // Move the other columns' selection onto the first related row so Right/Left lands on it.
                    if (related && hits.Count > 0)
                    {
                        var idx = col.Items.ToList().FindIndex(n => hits.Contains(n));
                        if (idx >= 0) col.SelectedIndex = idx;
                    }
                }
            }
            finally { _linking = false; }
        }
    }
}
