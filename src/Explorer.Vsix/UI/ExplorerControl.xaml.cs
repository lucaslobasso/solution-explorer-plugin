using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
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
    /// <summary>Things the user can ask for that need Visual Studio services; the shell carries them out.</summary>
    public enum ExplorerCommand { NewFile, NewFolder, Rename, Delete, Copy, Cut, Paste, OpenDiff, RevealInSolution, ShowMenu, TogglePin }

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

    /// <summary>One toggle next to the search box: a file extension or a kind of C# type.</summary>
    public sealed class FilterPill : INotifyPropertyChanged
    {
        private bool _isActive;
        public FilterPill(string label, string? extension, Explorer.Core.Indexing.CodeKind? kind) { Label = label; Extension = extension; Kind = kind; }
        public event PropertyChangedEventHandler? PropertyChanged;
        public string Label { get; }
        public string? Extension { get; }
        public Explorer.Core.Indexing.CodeKind? Kind { get; }
        public string Number { get; set; } = "";
        public bool IsActive
        {
            get => _isActive;
            set { if (_isActive != value) { _isActive = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsActive))); } }
        }
        public string Key => Extension ?? Kind.ToString()!;
    }

    /// <summary>A tab in the view strip.</summary>
    public sealed class ViewTab : INotifyPropertyChanged
    {
        private bool _isActive;
        public ViewTab(IExplorerView view, int index) { View = view; Number = index < 9 ? (index + 1).ToString() : ""; }
        public event PropertyChangedEventHandler? PropertyChanged;
        public IExplorerView View { get; }
        public string Number { get; }
        public string Title => View.Title;
        public bool IsActive
        {
            get => _isActive;
            set { if (_isActive != value) { _isActive = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsActive))); } }
        }
    }

    public partial class ExplorerControl : UserControl
    {
        private const int MaxResults = 200;
        private readonly ObservableCollection<SearchResultItem> _results = new ObservableCollection<SearchResultItem>();
        private readonly ObservableCollection<ViewTab> _tabs = new ObservableCollection<ViewTab>();
        private readonly ObservableCollection<FilterPill> _pills = new ObservableCollection<FilterPill>();
        private readonly HashSet<string> _staleViews = new HashSet<string>();
        private ExplorerSession? _session;
        private IExplorerView? _view;
        private CancellationTokenSource? _searchCts;
        private bool _inSearch;
        private bool _vim;
        private bool _vimFiltering;
        private bool _pendingG;

        public ExplorerControl()
        {
            InitializeComponent();
            ResultsList.ItemsSource = _results;
            ResultsList.DataContext = new ActiveFlag();
            StripHost.ItemsSource = _tabs;
            PillHost.ItemsSource = _pills;
            PreviewKeyDown += OnPreviewKeyDown;
            PreviewTextInput += OnPreviewTextInput;
            IsVisibleChanged += (s, e) => { if (IsVisible) Dispatcher.BeginInvoke(new Action(FocusColumns), DispatcherPriority.Input); };
            Unloaded += (s, e) => _searchCts?.Cancel();
            ApplyStripPosition("top");
            UpdateStatus();
        }

        /// <summary>Raised when the user opens a file (Enter or double click).</summary>
        public event Action<string>? OpenFileRequested;
        public event Action<ExplorerCommand>? CommandRequested;
        public event Action? KeyHintAccepted;
        public event Action? KeyHintDismissed;

        public bool KeyHintVisible
        {
            get => KeyHintBar.Visibility == Visibility.Visible;
            set => KeyHintBar.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        }

        public IExplorerView? ActiveView => _view;

        /// <summary>Attach (or detach, with null) the session for the open solution. UI thread.</summary>
        public void Bind(ExplorerSession? session)
        {
            if (ReferenceEquals(_session, session)) return;
            var previousViewId = _view?.Id;
            Detach();
            _session = session;
            if (session != null)
            {
                session.IndexUpdated += OnIndexUpdated;
                session.FilesChanged += OnFilesChanged;
                session.GitChanged += OnFilesChanged; // git markers and the Changes view refresh like a file change
                session.ConfigChanged += OnConfigChanged;
                AttachViews(previousViewId);
                RestoreState();
            }
            else
            {
                _tabs.Clear();
                SetActiveView(null);
            }
            _results.Clear();
            ShowResults(false);
            ApplySettings();
            UpdateStatus();
            RebuildPills();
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
                _session.GitChanged -= OnFilesChanged;
                _session.ConfigChanged -= OnConfigChanged;
            }
            SetActiveView(null);
        }

        // ---- views -----------------------------------------------------------------------------

        private void AttachViews(string? preferredViewId)
        {
            _tabs.Clear();
            _staleViews.Clear();
            var views = _session?.Views ?? new List<IExplorerView>();
            for (var i = 0; i < views.Count; i++) _tabs.Add(new ViewTab(views[i], i));
            StripBorder.Visibility = views.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            var pick = views.FirstOrDefault(v => v.Id == preferredViewId) ?? views.FirstOrDefault();
            SetActiveView(pick);
        }

        private void SetActiveView(IExplorerView? view)
        {
            if (_view != null)
            {
                _view.OpenFileRequested -= OnViewOpenFile;
                _view.PropertyChanged -= OnViewPropertyChanged;
                _view.Columns.CollectionChanged -= OnColumnsChanged;
            }
            _view = view;
            DataContext = view;
            foreach (var t in _tabs) t.IsActive = ReferenceEquals(t.View, view);
            if (view == null) return;

            if (_staleViews.Remove(view.Id)) view.Refresh();
            view.OpenFileRequested += OnViewOpenFile;
            view.PropertyChanged += OnViewPropertyChanged;
            view.Columns.CollectionChanged += OnColumnsChanged;
            Dispatcher.BeginInvoke(new Action(EnsureActiveColumnVisible), DispatcherPriority.Loaded);
        }

        /// <summary>Switch to the view at this position (0-based). False when there is none.</summary>
        public bool SwitchToView(int index)
        {
            var views = _session?.Views;
            if (views == null || index < 0 || index >= views.Count) return false;
            SetActiveView(views[index]);
            ClearVimState();
            NoteSelection();
            return true;
        }

        /// <summary>Select a file in whichever view shows it (active view first). False when no view contains it.</summary>
        public bool Reveal(string fullPath)
        {
            var views = _session?.Views;
            if (views == null || string.IsNullOrEmpty(fullPath)) return false;
            if (_session != null && SearchBox.Text.Length > 0) ClearSearch();
            ClearVimState();

            var ordered = new List<IExplorerView>();
            if (_view != null) ordered.Add(_view);
            ordered.AddRange(views.Where(v => !ReferenceEquals(v, _view)));
            foreach (var v in ordered)
            {
                if (!v.Reveal(fullPath)) continue;
                SetActiveView(v);
                FocusColumns();
                return true;
            }
            return false;
        }

        /// <summary>
        /// Ctrl+Enter from the Changes view: show this file in the first folder-style view (the solution tree). Hands the
        /// user from "what changed" to "where it lives" without losing the file.
        /// </summary>
        public bool RevealInSolutionView(string fullPath)
        {
            var views = _session?.Views;
            if (views == null || string.IsNullOrEmpty(fullPath)) return false;
            foreach (var v in views.Where(v => v is ColumnsViewModel))
            {
                if (!v.Reveal(fullPath)) continue;
                SetActiveView(v);
                ClearVimState();
                FocusColumns();
                return true;
            }
            return false;
        }

        // ---- settings and config ---------------------------------------------------------------

        private void ApplySettings()
        {
            var s = _session?.Config.Settings;
            _vim = s?.VimKeys == true;
            ApplyStripPosition(s?.ViewStrip ?? "top");
            var errors = _session?.Configuration.Errors;
            if (errors != null && errors.Count > 0)
            {
                ConfigErrorText.Text = (errors.Count == 1 ? "1 problem in the explorer config: " : errors.Count + " problems in the explorer config: ") + errors[0];
                ConfigErrorBar.Visibility = Visibility.Visible;
            }
            else ConfigErrorBar.Visibility = Visibility.Collapsed;
        }

        internal void ApplyStripPosition(string position)
        {
            Dock dock;
            switch ((position ?? "top").ToLowerInvariant())
            {
                case "bottom": dock = Dock.Bottom; break;
                case "left": dock = Dock.Left; break;
                case "right": dock = Dock.Right; break;
                default: dock = Dock.Top; break;
            }
            var vertical = dock == Dock.Left || dock == Dock.Right;
            DockPanel.SetDock(StripBorder, dock);
            var panel = new FrameworkElementFactory(typeof(StackPanel));
            panel.SetValue(StackPanel.OrientationProperty, vertical ? Orientation.Vertical : Orientation.Horizontal);
            StripHost.ItemsPanel = new ItemsPanelTemplate(panel);
            StripBorder.BorderThickness = dock == Dock.Top ? new Thickness(0, 0, 0, 1)
                : dock == Dock.Bottom ? new Thickness(0, 1, 0, 0)
                : dock == Dock.Left ? new Thickness(0, 0, 1, 0) : new Thickness(1, 0, 0, 0);
        }

        // ---- name prompt (new file, new folder, rename) ----------------------------------------

        private Func<string, string?>? _promptValidate;
        private Action<string>? _promptAccept;

        public bool IsPrompting => PromptBar.Visibility == Visibility.Visible;

        /// <summary>Ask for a name in the bar under the search box. <paramref name="validate"/> returns an error message or null.</summary>
        public void ShowPrompt(string title, string initial, int selectStart, int selectLength, Func<string, string?> validate, Action<string> accept)
        {
            _promptValidate = validate;
            _promptAccept = accept;
            PromptTitle.Text = title;
            PromptError.Text = "";
            PromptBar.Visibility = Visibility.Visible;
            PromptBox.Text = initial;
            PromptBox.Focus();
            PromptBox.Select(Math.Max(0, selectStart), Math.Max(0, Math.Min(selectLength, initial.Length - selectStart)));
        }

        public void ClosePrompt()
        {
            PromptBar.Visibility = Visibility.Collapsed;
            _promptValidate = null;
            _promptAccept = null;
            FocusColumns();
        }

        private void OnPromptTextChanged(object sender, TextChangedEventArgs e)
        {
            PromptError.Text = PromptBox.Text.Length == 0 || _promptValidate == null ? "" : (_promptValidate(PromptBox.Text) ?? "");
        }

        private void OnPromptKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) { AcceptPrompt(); e.Handled = true; }
            else if (e.Key == Key.Escape) { ClosePrompt(); e.Handled = true; }
        }

        internal string PromptText { get => PromptBox.Text; set => PromptBox.Text = value; }
        internal string PromptSelection => PromptBox.SelectedText;
        internal string PromptTitleText => IsPrompting ? PromptTitle.Text : "";
        internal string PromptErrorText => PromptError.Text;

        internal void AcceptPrompt()
        {
            if (_promptValidate == null || _promptAccept == null) return;
            var text = PromptBox.Text;
            var error = _promptValidate(text);
            if (error != null) { PromptError.Text = error; return; }
            var accept = _promptAccept;
            ClosePrompt();
            accept(text);
        }

        // ---- focus -----------------------------------------------------------------------------

        public void FocusColumns()
        {
            _inSearch = false;
            Keyboard.Focus(this);
            UpdatePillVisibility();
        }

        public void FocusSearch()
        {
            _inSearch = true;
            SearchBox.Focus();
            SearchBox.SelectAll();
            UpdatePillVisibility();
        }

        // ---- test hooks (also used by the Debug-only SelfTest) ---------------------------------

        internal bool InSearch => _inSearch;
        internal bool VimMode { get => _vim; set => _vim = value; }
        internal string SearchText => SearchBox.Text;
        internal string StatusLine => StatusText.Text;
        internal IReadOnlyList<SearchResultItem> Results => _results;
        internal string StripDock => DockPanel.GetDock(StripBorder).ToString();
        internal string ConfigErrorLine => ConfigErrorBar.Visibility == Visibility.Visible ? ConfigErrorText.Text : "";
        internal IReadOnlyList<ViewTab> Tabs => _tabs;
        internal string SolutionDirectory => _session?.Solution.Directory ?? "";

        /// <summary>Runs a key through the same handlers real input uses.</summary>
        internal void SimulateKey(Key key)
        {
            if (_inSearch) HandleSearchKey(key); else { HandleColumnKey(key); NoteSelection(); }
        }

        internal void SimulateText(string text)
        {
            foreach (var ch in text) HandleTextInput(ch.ToString());
        }

        internal void SimulateAltDigit(int digit) => SwitchToView(digit - 1);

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
            RebuildPills();
            if (SearchBox.Text.Trim().Length > 0 || _pills.Any(p => p.IsActive)) RunSearch();
#if DEBUG
            SelfTest.MaybeStart(this);
#endif
        }));

        private void OnFilesChanged() => Dispatcher.BeginInvoke(new Action(() =>
        {
            // Refresh what is on screen now; other views refresh when they are shown.
            if (_session != null) foreach (var v in _session.Views) _staleViews.Add(v.Id);
            if (_view != null) { _staleViews.Remove(_view.Id); _view.Refresh(); }
        }));

        private void OnConfigChanged() => Dispatcher.BeginInvoke(new Action(() =>
        {
            var id = _view?.Id;
            AttachViews(id);
            ApplySettings();
            UpdateStatus();
        }));

        private void OnViewOpenFile(string path) => OpenFileRequested?.Invoke(path);

        private void OnViewPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(IExplorerView.ActiveColumn))
                Dispatcher.BeginInvoke(new Action(EnsureActiveColumnVisible), DispatcherPriority.Loaded);
        }

        private void OnColumnsChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
            Dispatcher.BeginInvoke(new Action(EnsureActiveColumnVisible), DispatcherPriority.Loaded);

        private void EnsureActiveColumnVisible()
        {
            if (_view == null) return;
            if (ColumnsHost.ItemContainerGenerator.ContainerFromIndex(_view.ActiveColumn) is FrameworkElement fe) fe.BringIntoView();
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
            UpdateSearchMode();
        }

        /// <summary>Results replace the columns while there is a query or an active pill; otherwise the columns show.</summary>
        private void UpdateSearchMode()
        {
            UpdatePillVisibility();
            if (SearchBox.Text.Trim().Length == 0 && !_pills.Any(p => p.IsActive))
            {
                _searchCts?.Cancel();
                _results.Clear();
                ShowResults(false);
                return;
            }
            ShowResults(true);
            RunSearch();
        }

        // ---- pills (file types and kinds) -----------------------------------------------------

        private static readonly (string label, Explorer.Core.Indexing.CodeKind kind)[] KindPills =
        {
            ("interface", Explorer.Core.Indexing.CodeKind.Interface),
            ("enum", Explorer.Core.Indexing.CodeKind.Enum),
            ("class", Explorer.Core.Indexing.CodeKind.Class),
            ("record", Explorer.Core.Indexing.CodeKind.Record),
            ("struct", Explorer.Core.Indexing.CodeKind.Struct),
        };

        /// <summary>The most common extensions in this solution plus the C# kinds; active ones stay even if they drop out of the top.</summary>
        private void RebuildPills()
        {
            var session = _session;
            if (session == null) { _pills.Clear(); return; }
            var active = new HashSet<string>(_pills.Where(p => p.IsActive).Select(p => p.Key));
            var fresh = new List<FilterPill>();
            var extensions = Explorer.Core.Search.SearchService.TopExtensions(session.Index, 5).Select(kv => kv.Key).ToList();
            foreach (var kept in _pills.Where(p => p.IsActive && p.Extension != null && !extensions.Contains(p.Extension, StringComparer.OrdinalIgnoreCase)))
                extensions.Add(kept.Extension!);
            foreach (var ext in extensions) fresh.Add(new FilterPill(ext, ext, null));
            foreach (var (label, kind) in KindPills) fresh.Add(new FilterPill(label, null, kind));

            for (var i = 0; i < fresh.Count; i++)
            {
                fresh[i].Number = i < 9 ? (i + 1).ToString() : "";
                fresh[i].IsActive = active.Contains(fresh[i].Key);
            }
            _pills.Clear();
            foreach (var p in fresh) _pills.Add(p);
            UpdatePillVisibility();
        }

        private void UpdatePillVisibility()
        {
            var show = _pills.Count > 0 && (_inSearch || SearchBox.Text.Length > 0 || _pills.Any(p => p.IsActive));
            PillHost.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }

        private Explorer.Core.Search.SearchFilter BuildFilter()
        {
            var exts = _pills.Where(p => p.IsActive && p.Extension != null).Select(p => p.Extension!).ToList();
            var kinds = _pills.Where(p => p.IsActive && p.Kind != null).Select(p => p.Kind!.Value).ToList();
            return new Explorer.Core.Search.SearchFilter(exts, kinds);
        }

        private bool TogglePill(int index)
        {
            if (index < 0 || index >= _pills.Count) return false;
            _pills[index].IsActive = !_pills[index].IsActive;
            UpdateSearchMode();
            return true;
        }

        private void OnPillClick(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is FilterPill pill)
            {
                TogglePill(_pills.IndexOf(pill));
                FocusSearch();
                e.Handled = true;
            }
        }

        internal IReadOnlyList<FilterPill> Pills => _pills;
        internal void SimulatePill(int number) => TogglePill(number - 1);

        private void ShowResults(bool show)
        {
            ResultsList.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            ColumnsScroll.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
            if (!show && _session != null) EmptyText.Visibility = Visibility.Collapsed;
        }

        private void RunSearch()
        {
            var session = _session;
            if (session == null) return;
            var query = SearchBox.Text;
            var filter = BuildFilter();
            _searchCts?.Cancel();
            var cts = _searchCts = new CancellationTokenSource();
            var ct = cts.Token;

            Task.Run(() =>
            {
                try
                {
                    var hits = session.Search(query, MaxResults, ct, filter);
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

        /// <summary>Esc in the search box: clear the text and the pills and go back to the columns.</summary>
        private void ClearSearch()
        {
            foreach (var p in _pills) p.IsActive = false;
            SearchBox.Text = "";
            FocusColumns();
            UpdateSearchMode();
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

            // Ctrl+1..9 toggles a pill while searching.
            if (mods == ModifierKeys.Control && key >= Key.D1 && key <= Key.D9 && (_inSearch || ReferenceEquals(e.OriginalSource, SearchBox)))
            {
                e.Handled = TogglePill(key - Key.D1);
                return;
            }

            // Alt+1..9 jumps to a view.
            if (mods == ModifierKeys.Alt && key >= Key.D1 && key <= Key.D9)
            {
                e.Handled = SwitchToView(key - Key.D1);
                return;
            }

            if (ReferenceEquals(e.OriginalSource, PromptBox)) return; // the prompt handles its own keys
            if (ReferenceEquals(e.OriginalSource, SearchBox))
            {
                e.Handled = HandleSearchKey(key);
                return;
            }

            // Ctrl commands: only while the explorer is focused, so the editor's own Ctrl+N/C/X/V are untouched.
            if (mods == ModifierKeys.Control || mods == (ModifierKeys.Control | ModifierKeys.Shift))
            {
                var shift = (mods & ModifierKeys.Shift) != 0;
                ExplorerCommand? cmd = null;
                if (key == Key.N) cmd = shift ? ExplorerCommand.NewFolder : ExplorerCommand.NewFile;
                else if (!shift && key == Key.C) cmd = ExplorerCommand.Copy;
                else if (!shift && key == Key.X) cmd = ExplorerCommand.Cut;
                else if (!shift && key == Key.V) cmd = ExplorerCommand.Paste;
                else if (!shift && key == Key.D) cmd = ExplorerCommand.OpenDiff;
                else if (!shift && key == Key.P) cmd = ExplorerCommand.TogglePin;
                else if (!shift && key == Key.Enter) cmd = ExplorerCommand.RevealInSolution;
                if (cmd != null) { CommandRequested?.Invoke(cmd.Value); e.Handled = true; return; }
                if (!shift && key == Key.A && _view != null) { _view.MarkAll(); e.Handled = true; return; }
                return;
            }

            if (mods == ModifierKeys.Shift && (key == Key.Up || key == Key.Down) && _view != null)
            {
                _view.ExtendMark(key == Key.Down ? 1 : -1);
                e.Handled = true;
                return;
            }
            if (key == Key.Apps || (mods == ModifierKeys.Shift && key == Key.F10)) { RequestMenuFromKeyboard(); e.Handled = true; return; }
            if (mods != ModifierKeys.None && mods != ModifierKeys.Shift) return;
            e.Handled = HandleColumnKey(key);
            if (e.Handled) NoteSelection();
        }

        // ---- remembering where you were (view and selection survive restarts) -----------------

        private ExplorerSession? _restoredSession;

        /// <summary>Called after the user moves; the store saves a moment later, not on every key.</summary>
        private void NoteSelection()
        {
            if (_session == null || _view == null) return;
            _session.State.Remember(_view.Id, _view.CurrentNode?.FullPath);
        }

        /// <summary>First time a session is attached: return to the view and file the user was on last time.</summary>
        private void RestoreState()
        {
            var session = _session;
            if (session == null || ReferenceEquals(_restoredSession, session)) return;
            _restoredSession = session;
            var id = session.State.ActiveView;
            var view = session.Views.FirstOrDefault(v => v.Id == id);
            if (view == null) return;
            SetActiveView(view);
            var path = session.State.SelectedIn(view.Id);
            if (path != null) view.Reveal(path);
        }

        /// <summary>Runs an operation as if its key was pressed (used by the self-test).</summary>
        internal void SimulateCommand(ExplorerCommand command) => CommandRequested?.Invoke(command);

        private void OnPreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            if (ReferenceEquals(e.OriginalSource, SearchBox) || _inSearch) return;
            if (string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0])) return;
            e.Handled = HandleTextInput(e.Text);
        }

        /// <summary>Printable characters: type-to-filter, or vim commands when vim keys are on.</summary>
        private bool HandleTextInput(string text)
        {
            var view = _view;
            if (view == null || string.IsNullOrEmpty(text)) return false;

            if (_vim && !_vimFiltering)
            {
                var c = text[0];
                if (_pendingG && c != 'g') _pendingG = false;
                switch (c)
                {
                    case 'h': view.MoveLeft(); return true;
                    case 'j': view.MoveSelection(1); return true;
                    case 'k': view.MoveSelection(-1); return true;
                    case 'l': view.MoveRight(); return true;
                    case 'G': view.MoveToEnd(); return true;
                    case 'g':
                        if (_pendingG) { _pendingG = false; view.MoveToStart(); }
                        else _pendingG = true;
                        return true;
                    case 'o': view.Activate(); return true;
                    case '/': _vimFiltering = true; return true;
                    default: return true; // letters are commands in vim mode, never typed text
                }
            }

            view.SetFilter(view.FilterText + text);
            return true;
        }

        private void ClearVimState()
        {
            _vimFiltering = false;
            _pendingG = false;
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
            var view = _view;
            if (view == null) return false;
            switch (key)
            {
                case Key.Down: view.MoveSelection(1); return true;
                case Key.Up: view.MoveSelection(-1); return true;
                case Key.PageDown: view.MoveSelection(10); return true;
                case Key.PageUp: view.MoveSelection(-10); return true;
                case Key.Home: view.MoveToStart(); return true;
                case Key.End: view.MoveToEnd(); return true;
                case Key.Right: view.MoveRight(); return true;
                case Key.Left: view.MoveLeft(); return true;
                case Key.Back:
                    if (view.FilterText.Length > 0) view.SetFilter(view.FilterText.Substring(0, view.FilterText.Length - 1));
                    else view.MoveLeft();
                    return true;
                case Key.Escape:
                    if (view.FilterText.Length > 0 || _vimFiltering) { view.SetFilter(""); ClearVimState(); return true; }
                    if (view.Columns.Any(c => c.Marked.Count > 0)) { view.ClearMarks(); return true; }
                    return false;
                case Key.Insert: view.ToggleMarkAndAdvance(); return true;
                case Key.F2: CommandRequested?.Invoke(ExplorerCommand.Rename); return true;
                case Key.Delete: CommandRequested?.Invoke(ExplorerCommand.Delete); return true;
                case Key.Enter: view.Activate(); return true;
                case Key.F5: view.Refresh(); return true;
                default: return false;
            }
        }

        // ---- mouse (selection and open only; there is no drag and drop anywhere) ----------------

        private bool TryResolveRow(object sender, out int column, out int index)
        {
            column = index = -1;
            if (!(sender is ListBoxItem item) || _view == null) return false;
            var lb = ItemsControl.ItemsControlFromItemContainer(item) as ListBox;
            if (lb == null || !(lb.DataContext is ColumnViewModel col)) return false;
            column = _view.Columns.IndexOf(col);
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
            if (TryResolveRow(sender, out var c, out var i)) _view!.Select(c, i);
            FocusColumns();
            NoteSelection();
            e.Handled = true;
        }

        /// <summary>Screen position (device pixels) where the next Visual Studio context menu should appear.</summary>
        public Point MenuScreenPoint { get; private set; }

        private void OnRowRightClick(object sender, MouseButtonEventArgs e)
        {
            if (sender is ListBoxItem && TryResolveRow(sender, out var c, out var i)) _view!.Select(c, i);
            FocusColumns();
            MenuScreenPoint = PointToScreen(e.GetPosition(this));
            CommandRequested?.Invoke(ExplorerCommand.ShowMenu);
            e.Handled = true;
        }

        /// <summary>Menu key / Shift+F10: open the menu for the current row, next to the mouse (or the middle of the window).</summary>
        private void RequestMenuFromKeyboard()
        {
            var mouse = Mouse.GetPosition(this);
            var inside = mouse.X >= 0 && mouse.Y >= 0 && mouse.X <= ActualWidth && mouse.Y <= ActualHeight;
            MenuScreenPoint = PointToScreen(inside ? mouse : new Point(Math.Min(300, ActualWidth / 2), 120));
            CommandRequested?.Invoke(ExplorerCommand.ShowMenu);
        }

        internal void SimulateMenu()
        {
            MenuScreenPoint = PointToScreen(new Point(150, 90));
            // The menu runs its own message loop; post it so the test script keeps running while it is open.
            Dispatcher.BeginInvoke(new Action(() => CommandRequested?.Invoke(ExplorerCommand.ShowMenu)));
        }

        private void OnRowDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (sender is ListBoxItem item && item.DataContext is SearchResultItem r)
            {
                OpenFileRequested?.Invoke(r.Path);
                e.Handled = true;
                return;
            }
            if (TryResolveRow(sender, out var c, out var i)) _view!.Activate(c, i);
            e.Handled = true;
        }

        private void OnColumnSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (sender is ListBox lb && lb.SelectedItem != null) lb.ScrollIntoView(lb.SelectedItem);
        }

        private void OnViewTabClick(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is ViewTab tab)
            {
                SetActiveView(tab.View);
                ClearVimState();
                FocusColumns();
                e.Handled = true;
            }
        }

        // ---- key hint --------------------------------------------------------------------------

        private void OnKeyHintYes(object sender, RoutedEventArgs e) => KeyHintAccepted?.Invoke();
        private void OnKeyHintNo(object sender, RoutedEventArgs e) => KeyHintDismissed?.Invoke();
    }
}
