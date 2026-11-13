using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Explorer.Core.Model;
using Explorer.Core.Search;

namespace Explorer.Core.ViewModels
{
    /// <summary>
    /// One list in a view. <see cref="Items"/> is what is shown: the source items narrowed by the type-to-filter
    /// text and, in "filter" linked mode, by the linked selection from another column.
    /// </summary>
    public sealed class ColumnViewModel : INotifyPropertyChanged
    {
        private IReadOnlyList<ExplorerNode> _source;
        private IReadOnlyList<ExplorerNode> _items;
        private int _selectedIndex = -1;
        private string _filterText = "";
        private HashSet<ExplorerNode>? _linkFilter;
        private bool _isActive;

        public ColumnViewModel(ExplorerNode? owner, IReadOnlyList<ExplorerNode> items, string? title = null)
        {
            Owner = owner; _source = items; _items = items; Title = title ?? "";
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        /// <summary>The node whose children this column lists; null for the first column or an independent list.</summary>
        public ExplorerNode? Owner { get; internal set; }
        public string Title { get; }

        /// <summary>Everything the column could show before filtering.</summary>
        public IReadOnlyList<ExplorerNode> SourceItems
        {
            get => _source;
            internal set { _source = value; Reapply(keepSelected: Selected); }
        }

        public IReadOnlyList<ExplorerNode> Items => _items;

        public int SelectedIndex
        {
            get => _selectedIndex;
            internal set { if (_selectedIndex != value) { _selectedIndex = value; Raise(nameof(SelectedIndex)); Raise(nameof(Selected)); } }
        }

        public ExplorerNode? Selected => _selectedIndex >= 0 && _selectedIndex < _items.Count ? _items[_selectedIndex] : null;

        public string FilterText => _filterText;
        public bool HasHeader => Title.Length > 0 || _filterText.Length > 0 || _linkFilter != null;

        /// <summary>True for the column that currently receives keyboard input (drawn with the strong highlight).</summary>
        public bool IsActive
        {
            get => _isActive;
            internal set { if (_isActive != value) { _isActive = value; Raise(nameof(IsActive)); } }
        }

        internal void SetFilterText(string text)
        {
            var keep = Selected;
            _filterText = text ?? "";
            Reapply(keep);
            Raise(nameof(FilterText));
            Raise(nameof(HasHeader));
        }

        /// <summary>Linked selection in "filter" mode: only these rows are shown. Null removes the restriction.</summary>
        internal void SetLinkFilter(HashSet<ExplorerNode>? allowed)
        {
            var keep = Selected;
            _linkFilter = allowed;
            Reapply(keep);
            Raise(nameof(HasHeader));
        }

        internal int IndexOfItem(ExplorerNode node) => _items.IndexOfNode(node);

        // ---- multi-selection ------------------------------------------------------------------

        /// <summary>Rows currently marked in this column, in display order.</summary>
        public IReadOnlyList<ExplorerNode> Marked => _source.Where(n => n.IsMarked).ToList();

        internal void ToggleMark(int index)
        {
            if (index >= 0 && index < _items.Count) _items[index].IsMarked = !_items[index].IsMarked;
        }

        internal void SetMarkRange(int from, int to, bool marked)
        {
            if (_items.Count == 0) return;
            var a = Math.Max(0, Math.Min(from, to));
            var b = Math.Min(_items.Count - 1, Math.Max(from, to));
            for (var i = a; i <= b; i++) _items[i].IsMarked = marked;
        }

        internal void MarkAll()
        {
            foreach (var n in _items) n.IsMarked = true;
        }

        internal void ClearMarks()
        {
            foreach (var n in _source) n.IsMarked = false;
        }

        private void Reapply(ExplorerNode? keepSelected)
        {
            IEnumerable<ExplorerNode> q = _source;
            if (_linkFilter != null) q = q.Where(n => _linkFilter.Contains(n));
            if (_filterText.Length > 0) q = q.Where(n => FuzzyMatcher.Score(_filterText, n.Name) >= 0);
            _items = ReferenceEquals(q, _source) ? _source : q.ToList();
            Raise(nameof(Items));
            var idx = keepSelected == null ? -1 : _items.IndexOfNode(keepSelected);
            SelectedIndex = idx >= 0 ? idx : (_items.Count > 0 ? 0 : -1);
            Raise(nameof(Selected));
        }

        private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
