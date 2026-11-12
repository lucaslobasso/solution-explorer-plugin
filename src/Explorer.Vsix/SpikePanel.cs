using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace Explorer.Vsix
{
    /// <summary>
    /// M0 spike panel (PLAN.md section 5, M0). Not the real UI: it exists so the risky Visual Studio
    /// behaviours can be tried by hand in the experimental instance and recorded in docs/decisions.md.
    /// Code-only WPF on purpose; no XAML needed yet.
    /// </summary>
    internal sealed class SpikePanel : DockPanel
    {
        private readonly ToolWindowPane _pane;
        private readonly TextBox _log = new TextBox
        {
            IsReadOnly = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = true,
            Margin = new Thickness(8),
        };

        public SpikePanel(ToolWindowPane pane)
        {
            _pane = pane;
            AllowDrop = false; // spec: no drag and drop anywhere
            Focusable = true;

            var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8) };
            DockPanel.SetDock(bar, Dock.Top);
            bar.Children.Add(MakeButton("Pin this tab", PinTab));
            bar.Children.Add(MakeButton("Show frame info", ShowFrameInfo));
            Children.Add(bar);

            var hint = new TextBlock
            {
                Margin = new Thickness(8, 0, 8, 0),
                TextWrapping = TextWrapping.Wrap,
                Text = "M0 spike panel. Press keys here (try Ctrl+L) to see whether they reach this window. " +
                       "Then use Close All Tabs and watch whether this tab survives.",
            };
            DockPanel.SetDock(hint, Dock.Top);
            Children.Add(hint);
            Children.Add(_log);

            PreviewKeyDown += OnPreviewKeyDown;
            Loaded += (s, e) => Append("Window loaded.");
        }

        private static Button MakeButton(string text, RoutedEventHandler onClick)
        {
            var b = new Button { Content = text, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(8, 2, 8, 2) };
            b.Click += onClick;
            return b;
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            Append($"Key: {Keyboard.Modifiers}+{key}");
        }

        private void PinTab(object sender, RoutedEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!(_pane.Frame is IVsWindowFrame frame)) { Append("No frame."); return; }
            int hr = frame.SetProperty((int)__VSFPROPID5.VSFPROPID_IsPinned, true);
            Append($"SetProperty(VSFPROPID_IsPinned = true) -> HRESULT 0x{hr:X8}");
        }

        private void ShowFrameInfo(object sender, RoutedEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!(_pane.Frame is IVsWindowFrame frame)) { Append("No frame."); return; }
            Append($"IsOnScreen = {frame.IsOnScreen(out int onScreen)} ({onScreen}), IsVisible = {frame.IsVisible()}");
            if (frame.GetProperty((int)__VSFPROPID5.VSFPROPID_IsPinned, out object pinned) == 0)
                Append($"VSFPROPID_IsPinned = {pinned}");
            if (frame.GetProperty((int)__VSFPROPID.VSFPROPID_FrameMode, out object mode) == 0)
                Append($"FrameMode = {mode}");
        }

        private void Append(string line) => _log.AppendText($"{DateTime.Now:HH:mm:ss.fff}  {line}{Environment.NewLine}");
    }
}
