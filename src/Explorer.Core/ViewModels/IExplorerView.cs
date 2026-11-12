using System;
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

        /// <summary>Type-to-filter text for the active column ("" clears it).</summary>
        string FilterText { get; }
        void SetFilter(string text);
    }
}
