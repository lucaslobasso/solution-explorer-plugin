using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using Explorer.Core.Model;

namespace Explorer.Core.ViewModels
{
    /// <summary>One list in the columns view: the children of <see cref="Owner"/> (or the roots).</summary>
    public sealed class ColumnViewModel : INotifyPropertyChanged
    {
        private IReadOnlyList<ExplorerNode> _items;
        private int _selectedIndex = -1;

        public ColumnViewModel(ExplorerNode? owner, IReadOnlyList<ExplorerNode> items)
        {
            Owner = owner; _items = items;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        /// <summary>The node whose children this column lists; null for the first column.</summary>
        public ExplorerNode? Owner { get; internal set; }

        public IReadOnlyList<ExplorerNode> Items
        {
            get => _items;
            internal set { _items = value; Raise(nameof(Items)); }
        }

        public int SelectedIndex
        {
            get => _selectedIndex;
            internal set { if (_selectedIndex != value) { _selectedIndex = value; Raise(nameof(SelectedIndex)); Raise(nameof(Selected)); } }
        }

        public ExplorerNode? Selected => _selectedIndex >= 0 && _selectedIndex < _items.Count ? _items[_selectedIndex] : null;

        /// <summary>True for the column that currently receives keyboard input (drawn with the strong highlight).</summary>
        public bool IsActive
        {
            get => _isActive;
            internal set { if (_isActive != value) { _isActive = value; Raise(nameof(IsActive)); } }
        }
        private bool _isActive;

        private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>
    /// Finder-style navigation (spec section 4): each column lists the children of the selection in the
    /// previous one. Pure logic, no WPF, so it is unit-tested and reusable by a VS Code port.
    /// </summary>
    public sealed class ColumnsViewModel : INotifyPropertyChanged
    {
        private readonly IReadOnlyList<ExplorerNode> _roots;
        private int _activeColumn;

        public ColumnsViewModel(IReadOnlyList<ExplorerNode> roots)
        {
            _roots = roots;
            Columns = new ObservableCollection<ColumnViewModel> { new ColumnViewModel(null, roots) };
            if (roots.Count > 0) Select(0, 0);
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        /// <summary>Raised when the user opens a file (Enter or double click).</summary>
        public event Action<string>? OpenFileRequested;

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
                UpdateActiveFlags();
            }
        }

        private void UpdateActiveFlags()
        {
            for (var i = 0; i < Columns.Count; i++) Columns[i].IsActive = i == _activeColumn;
        }

        public ExplorerNode? CurrentNode => Columns[ActiveColumn].Selected;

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

        /// <summary>Double click on an item.</summary>
        public void Activate(int column, int index)
        {
            Select(column, index);
            Activate();
        }

        /// <summary>
        /// Re-read the listings from disk, keeping the current path of selections where it still exists.
        /// Called after files change on disk.
        /// </summary>
        public void Refresh()
        {
            var selectedNames = Columns.Select(c => c.Selected?.Name).ToList();
            var active = ActiveColumn;

            Columns[0].Items = _roots;
            var column = 0;
            ExplorerNode? node = null;
            while (true)
            {
                var col = Columns[column];
                var name = selectedNames[column];
                var idx = name == null ? -1 : IndexOf(col.Items, name);
                col.SelectedIndex = idx;
                node = idx >= 0 ? col.Items[idx] : null;
                if (node == null || !node.IsContainer || column + 1 >= Columns.Count) break;

                node.Invalidate();
                var kids = node.GetChildren();
                var next = Columns[column + 1];
                next.Owner = node;
                next.Items = kids;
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
