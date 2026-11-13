using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using Explorer.Core.Model;

namespace Explorer.Core.ViewModels
{
    /// <summary>What the screen needs from any view: its columns plus keyboard and mouse navigation.</summary>
    public interface IExplorerView : INotifyPropertyChanged
    {
        string Id { get; }
        string Title { get; }
        ObservableCollection<ColumnViewModel> Columns { get; }
        int ActiveColumn { get; }
        ExplorerNode? CurrentNode { get; }

        /// <summary>Raised when the user opens a file (Enter or double click).</summary>
        event Action<string>? OpenFileRequested;

        void Select(int column, int index);
        void MoveSelection(int delta);
        void MoveToStart();
        void MoveToEnd();
        void MoveRight();
        void MoveLeft();
        void Activate();
        void Activate(int column, int index);

        /// <summary>Re-read listings from disk after files changed, keeping selections where they still exist.</summary>
        void Refresh();

        /// <summary>Select a file by full path. False when the view does not contain it.</summary>
        bool Reveal(string fullPath);

        /// <summary>Marked rows in the active column, or just the current row when nothing is marked. What an operation acts on.</summary>
        IReadOnlyList<ExplorerNode> Targets { get; }
        /// <summary>Insert: mark or unmark the current row and move down.</summary>
        void ToggleMarkAndAdvance();
        /// <summary>Shift+Up/Down: extend the marked range from the current row.</summary>
        void ExtendMark(int delta);
        void MarkAll();
        void ClearMarks();

        /// <summary>Type-to-filter text for the active column ("" clears it).</summary>
        string FilterText { get; }
        void SetFilter(string text);
    }
}
