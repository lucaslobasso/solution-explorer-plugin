using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Explorer.Core;
using Explorer.Core.ViewModels;

namespace Explorer.Vsix.UI
{
    public sealed class SearchResultItem
    {
        public string Name { get; set; } = "";
        public string Folder { get; set; } = "";
        public string Path { get; set; } = "";
    }

    /// <summary>The results list is always the "active" list, so rows use the strong selection colour.</summary>
    public sealed class ActiveFlag
    {
        public bool IsActive => true;
    }

    public partial class ExplorerControl : UserControl
    {
        private const int MaxResults = 200;
        private readonly ObservableCollection<SearchResultItem> _results = new ObservableCollection<SearchResultItem>();
        private ExplorerSession? _session;
        private ColumnsViewModel? _vm;
        private CancellationTokenSource? _searchCts;

        public ExplorerControl()
        {
            InitializeComponent();
            ResultsList.ItemsSource = _results;
            ResultsList.DataContext = new ActiveFlag();
            PreviewKeyDown += OnPreviewKeyDown;
            IsVisibleChanged += (s, e) => { if (IsVisible) Dispatcher.BeginInvoke(new Action(FocusColumns), DispatcherPriority.Input); };
            Unloaded += (s, e) => _searchCts?.Cancel();
            UpdateStatus();
        }

        /// <summary>Raised when the user opens a file (Enter or double click).</summary>
        public event Action<string>? OpenFileRequested;
        public event Action? KeyHintAccepted;
        public event Action? KeyHintDismissed;

        public bool KeyHintVisible
        {
            get => KeyHintBar.Visibility == Visibility.Visible;
            set => KeyHintBar.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        }

        public ColumnsViewModel? Columns => _vm;

        /// <summary>Attach (or detach, with null) the session for the open solution. UI thread.</summary>
        public void Bind(ExplorerSession? session)
        {
            if (ReferenceEquals(_session, session)) return;
            Detach();
            _session = session;
            _vm = session?.Columns;
            DataContext = _vm;
            if (session != null && _vm != null)
            {
                session.IndexUpdated += OnIndexUpdated;
                session.FilesChanged += OnFilesChanged;
                _vm.OpenFileRequested += OnVmOpenFile;
                _vm.PropertyChanged += OnVmPropertyChanged;
                _vm.Columns.CollectionChanged += OnColumnsChanged;
            }
            _results.Clear();
            ShowResults(false);
            UpdateStatus();
            Dispatcher.BeginInvoke(new Action(EnsureActiveColumnVisible), DispatcherPriority.Loaded);
#if DEBUG
            if (session != null && session.IndexReady) SelfTest.MaybeStart(this);
#endif
        }

        private void Detach()
        {
            _searchCts?.Cancel();
            if (_session != null)
            {
                _session.IndexUpdated -= OnIndexUpdated;
                _session.FilesChanged -= OnFilesChanged;
            }
            if (_vm != null)
            {
                _vm.OpenFileRequested -= OnVmOpenFile;
                _vm.PropertyChanged -= OnVmPropertyChanged;
                _vm.Columns.CollectionChanged -= OnColumnsChanged;
            }
        }

        // ---- focus -----------------------------------------------------------------------------

        private bool _inSearch;

        public void FocusColumns()
        {
            _inSearch = false;
            Keyboard.Focus(this);
        }

        public void FocusSearch()
        {
            _inSearch = true;
            SearchBox.Focus();
            SearchBox.SelectAll();
        }

        // ---- test hooks (also used by the Debug-only SelfTest) ---------------------------------

        internal bool InSearch => _inSearch;
        internal string SearchText => SearchBox.Text;
        internal string StatusLine => StatusText.Text;
        internal System.Collections.Generic.IReadOnlyList<SearchResultItem> Results => _results;

        /// <summary>Runs a key through the same handlers real input uses.</summary>
        internal void SimulateKey(Key key)
        {
            if (_inSearch) HandleSearchKey(key); else HandleColumnKey(key);
        }

        internal void SimulateCtrlL() => FocusSearch();

        internal void SimulateSearch(string text)
        {
            FocusSearch();
            SearchBox.Text = text;
        }

        // ---- session events (arrive on background threads) -------------------------------------

        private void OnIndexUpdated() => Dispatcher.BeginInvoke(new Action(() =>
        {
            UpdateStatus();
            if (SearchBox.Text.Length > 0) RunSearch();
#if DEBUG
            SelfTest.MaybeStart(this);
#endif
        }));

        private void OnFilesChanged() => Dispatcher.BeginInvoke(new Action(() => _vm?.Refresh()));

        private void OnVmOpenFile(string path) => OpenFileRequested?.Invoke(path);

        private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ColumnsViewModel.ActiveColumn))
                Dispatcher.BeginInvoke(new Action(EnsureActiveColumnVisible), DispatcherPriority.Loaded);
        }

        private void OnColumnsChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
            Dispatcher.BeginInvoke(new Action(EnsureActiveColumnVisible), DispatcherPriority.Loaded);

        private void EnsureActiveColumnVisible()
        {
            if (_vm == null) return;
            if (ColumnsHost.ItemContainerGenerator.ContainerFromIndex(_vm.ActiveColumn) is FrameworkElement fe) fe.BringIntoView();
        }

        private void UpdateStatus()
        {
            if (_session == null)
            {
                StatusText.Text = "";
                EmptyText.Text = "No solution is open.";
                EmptyText.Visibility = Visibility.Visible;
                return;
            }
            EmptyText.Visibility = Visibility.Collapsed;
            StatusText.Text = _session.IndexReady ? _session.Index.FileCount.ToString("N0") + " files" : "Indexing…";
        }

        // ---- search ----------------------------------------------------------------------------

        private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
        {
            SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (SearchBox.Text.Trim().Length == 0)
            {
                _searchCts?.Cancel();
                _results.Clear();
                ShowResults(false);
                return;
            }
            ShowResults(true);
            RunSearch();
        }

        private void ShowResults(bool show)
        {
            ResultsList.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            ColumnsScroll.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        }

        private void RunSearch()
        {
            var session = _session;
            if (session == null) return;
            var query = SearchBox.Text;
            _searchCts?.Cancel();
            var cts = _searchCts = new CancellationTokenSource();
            var ct = cts.Token;

            Task.Run(() =>
            {
                try
                {
                    var hits = session.Search(query, MaxResults, ct);
                    var index = session.Index;
                    var items = new List<SearchResultItem>(hits.Count);
                    foreach (var h in hits)
                    {
                        var rel = index.RelativePath(h.File);
                        var slash = rel.LastIndexOf('/');
                        var root = index.RootNameOf(h.File);
                        items.Add(new SearchResultItem
                        {
                            Name = index.FileName(h.File),
                            Folder = slash < 0 ? root : root + "/" + rel.Substring(0, slash),
                            Path = index.FilePath(h.File),
                        });
                    }
                    if (ct.IsCancellationRequested) return;
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (ct.IsCancellationRequested) return;
                        _results.Clear();
                        foreach (var i in items) _results.Add(i);
                        if (_results.Count > 0) ResultsList.SelectedIndex = 0;
                        EmptyText.Text = _results.Count == 0 ? (session.IndexReady ? "No matching files." : "Indexing…") : "";
                        EmptyText.Visibility = _results.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                    }));
                }
                catch (OperationCanceledException) { }
            });
        }

        private void MoveResult(int delta)
        {
            if (_results.Count == 0) return;
            var next = Math.Max(0, Math.Min(_results.Count - 1, Math.Max(0, ResultsList.SelectedIndex) + delta));
            ResultsList.SelectedIndex = next;
            ResultsList.ScrollIntoView(ResultsList.SelectedItem);
        }

        private void OpenSelectedResult()
        {
            if (ResultsList.SelectedItem is SearchResultItem r) OpenFileRequested?.Invoke(r.Path);
        }

        private void ClearSearch()
        {
            SearchBox.Text = "";
            FocusColumns();
        }

        // ---- keyboard --------------------------------------------------------------------------

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            var mods = Keyboard.Modifiers;

            // Ctrl+L only means "focus search" while the explorer has focus; the editor keeps its own meaning.
            if (key == Key.L && mods == ModifierKeys.Control)
            {
                FocusSearch();
                e.Handled = true;
                return;
            }

            if (ReferenceEquals(e.OriginalSource, SearchBox))
            {
                e.Handled = HandleSearchKey(key);
                return;
            }
            if (mods != ModifierKeys.None && mods != ModifierKeys.Shift) return;
            e.Handled = HandleColumnKey(key);
        }

        private bool HandleSearchKey(Key key)
        {
            switch (key)
            {
                case Key.Down: MoveResult(1); return true;
                case Key.Up: MoveResult(-1); return true;
                case Key.PageDown: MoveResult(10); return true;
                case Key.PageUp: MoveResult(-10); return true;
                case Key.Enter: OpenSelectedResult(); return true;
                case Key.Escape: ClearSearch(); return true;
                default: return false;
            }
        }

        private bool HandleColumnKey(Key key)
        {
            var vm = _vm;
            if (vm == null) return false;
            switch (key)
            {
                case Key.Down: vm.MoveSelection(1); return true;
                case Key.Up: vm.MoveSelection(-1); return true;
                case Key.PageDown: vm.MoveSelection(10); return true;
                case Key.PageUp: vm.MoveSelection(-10); return true;
                case Key.Home: vm.MoveToStart(); return true;
                case Key.End: vm.MoveToEnd(); return true;
                case Key.Right: vm.MoveRight(); return true;
                case Key.Left:
                case Key.Back: vm.MoveLeft(); return true;
                case Key.Enter: vm.Activate(); return true;
                case Key.F5: vm.Refresh(); return true;
                default: return false;
            }
        }

        // ---- mouse (selection and open only; there is no drag and drop anywhere) ----------------

        private bool TryResolveRow(object sender, out int column, out int index)
        {
            column = index = -1;
            if (!(sender is ListBoxItem item) || _vm == null) return false;
            var lb = ItemsControl.ItemsControlFromItemContainer(item) as ListBox;
            if (lb == null || !(lb.DataContext is ColumnViewModel col)) return false;
            column = _vm.Columns.IndexOf(col);
            index = lb.ItemContainerGenerator.IndexFromContainer(item);
            return column >= 0 && index >= 0;
        }

        private void OnRowMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is ListBoxItem item && item.DataContext is SearchResultItem)
            {
                ResultsList.SelectedItem = item.DataContext;
                FocusSearch();
                e.Handled = true;
                return;
            }
            if (TryResolveRow(sender, out var c, out var i)) _vm!.Select(c, i);
            FocusColumns();
            e.Handled = true;
        }

        private void OnRowDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (sender is ListBoxItem item && item.DataContext is SearchResultItem r)
            {
                OpenFileRequested?.Invoke(r.Path);
                e.Handled = true;
                return;
            }
            if (TryResolveRow(sender, out var c, out var i)) _vm!.Activate(c, i);
            e.Handled = true;
        }

        private void OnColumnSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (sender is ListBox lb && lb.SelectedItem != null) lb.ScrollIntoView(lb.SelectedItem);
        }

        // ---- key hint --------------------------------------------------------------------------

        private void OnKeyHintYes(object sender, RoutedEventArgs e) => KeyHintAccepted?.Invoke();
        private void OnKeyHintNo(object sender, RoutedEventArgs e) => KeyHintDismissed?.Invoke();
    }
}
