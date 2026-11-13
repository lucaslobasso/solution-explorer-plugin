using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Explorer.Core.Operations;
using Microsoft.VisualStudio.PlatformUI;

namespace Explorer.Vsix.UI
{
    public enum LinkedRenameChoice { Cancel, RenameOnlyThis, RenameSelected }

    /// <summary>
    /// After a rename: the related files with how they would end up. Tick the ones to rename and edit any new name
    /// first (spec section 5). Nothing happens until a button is pressed.
    /// </summary>
    internal static class LinkedRenameDialog
    {
#if DEBUG
        /// <summary>Self-test only: choose without showing the dialog.</summary>
        public static Func<IList<RenameProposal>, LinkedRenameChoice>? TestChoice;
        public static IReadOnlyList<string>? LastLines;
#endif

        public static LinkedRenameChoice Show(string mainOld, string mainNew, IList<RenameProposal> proposals)
        {
#if DEBUG
            LastLines = proposals.Select(p => (p.Selected ? "[x] " : "[ ] ") + p.OldName + " -> " + p.NewName + (p.Conflict != null ? "  (" + p.Conflict + ")" : "")).ToList();
            if (TestChoice != null) return TestChoice(proposals);
#endif
            var choice = LinkedRenameChoice.Cancel;
            var window = new DialogWindow
            {
                Title = "Rename related files",
                Width = 760,
                SizeToContent = SizeToContent.Height,
                MaxHeight = 680,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.NoResize,
                HasMaximizeButton = false,
                HasMinimizeButton = false,
            };
            window.SetResourceReference(Window.BackgroundProperty, EnvironmentColors.ToolWindowBackgroundBrushKey);
            window.SetResourceReference(Window.ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);

            var root = new Grid { Margin = new Thickness(16) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var head = new TextBlock
            {
                Text = mainOld + "  →  " + mainNew + "\r\nThese related files have the same name. Choose which to rename too, and fix any name you want different.",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10),
            };
            Grid.SetRow(head, 0);
            root.Children.Add(head);

            var rows = new StackPanel();
            foreach (var p in proposals)
            {
                var row = new Grid { Margin = new Thickness(0, 0, 0, 4) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var check = new CheckBox { IsChecked = p.Selected, IsEnabled = p.Conflict == null, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
                var captured = p;
                check.Checked += (s, e) => captured.Selected = true;
                check.Unchecked += (s, e) => captured.Selected = false;
                Grid.SetColumn(check, 0);
                row.Children.Add(check);

                var old = new TextBlock { Text = p.OldName + (p.IsFolder ? "  (folder)" : ""), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 10, 0) };
                Grid.SetColumn(old, 1);
                row.Children.Add(old);

                var box = new TextBox { Text = p.NewName, IsEnabled = p.Conflict == null, Padding = new Thickness(4, 2, 4, 2), ToolTip = p.Conflict };
                box.SetResourceReference(Control.BackgroundProperty, EnvironmentColors.ComboBoxBackgroundBrushKey);
                box.SetResourceReference(Control.ForegroundProperty, EnvironmentColors.ComboBoxTextBrushKey);
                box.TextChanged += (s, e) => captured.NewName = box.Text.Trim();
                Grid.SetColumn(box, 2);
                row.Children.Add(box);

                if (p.Conflict != null)
                {
                    old.Text += "   — " + p.Conflict;
                    old.Foreground = System.Windows.Media.Brushes.IndianRed;
                }
                rows.Children.Add(row);
            }
            var scroll = new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 380 };
            Grid.SetRow(scroll, 1);
            root.Children.Add(scroll);

            var note = new TextBlock
            {
                Text = "A rename across several files is not one undo step. Use source control to revert it if needed.",
                Opacity = 0.65, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0),
            };
            var okSelected = new Button { Content = "Rename selected", IsDefault = true, MinWidth = 120, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 8, 0) };
            okSelected.Click += (s, e) => { choice = LinkedRenameChoice.RenameSelected; window.DialogResult = true; };
            var onlyThis = new Button { Content = "Only this one", MinWidth = 110, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 8, 0) };
            onlyThis.Click += (s, e) => { choice = LinkedRenameChoice.RenameOnlyThis; window.DialogResult = true; };
            var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 90, Padding = new Thickness(12, 4, 12, 4) };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            buttons.Children.Add(okSelected);
            buttons.Children.Add(onlyThis);
            buttons.Children.Add(cancel);
            var bottom = new StackPanel();
            bottom.Children.Add(note);
            bottom.Children.Add(buttons);
            Grid.SetRow(bottom, 2);
            root.Children.Add(bottom);

            window.Content = root;
            window.Loaded += (s, e) => okSelected.Focus();
            window.ShowModal();
            return choice;
        }
    }
}
