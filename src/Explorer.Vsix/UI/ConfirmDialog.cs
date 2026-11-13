using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.VisualStudio.PlatformUI;

namespace Explorer.Vsix.UI
{
    /// <summary>
    /// The confirmation shown before every delete and every paste (spec section 5): what will happen, to which items.
    /// Enter confirms, Esc cancels. Themed with Visual Studio's colours.
    /// </summary>
    internal static class ConfirmDialog
    {
#if DEBUG
        /// <summary>Self-test only: answer without showing the dialog (and remember what was asked).</summary>
        public static bool? TestAnswer;
        public static string? LastHeading;
        public static IReadOnlyList<string>? LastLines;
#endif

        public static bool Show(string title, string heading, IReadOnlyList<string> lines, string okText)
        {
#if DEBUG
            LastHeading = heading;
            LastLines = lines;
            if (TestAnswer.HasValue) return TestAnswer.Value;
#endif
            var window = new DialogWindow
            {
                Title = title,
                Width = 640,
                SizeToContent = SizeToContent.Height,
                MaxHeight = 620,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.NoResize,
                HasMaximizeButton = false,
                HasMinimizeButton = false,
            };
            window.SetResourceReference(Window.BackgroundProperty, EnvironmentColors.ToolWindowBackgroundBrushKey);
            window.SetResourceReference(Window.ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);

            var grid = new Grid { Margin = new Thickness(16) };
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var head = new TextBlock { Text = heading, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10) };
            head.SetResourceReference(TextBlock.ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
            Grid.SetRow(head, 0);
            grid.Children.Add(head);

            var shown = lines.Take(200).ToList();
            if (lines.Count > shown.Count) shown.Add("… and " + (lines.Count - shown.Count) + " more");
            var list = new ListBox { ItemsSource = shown, MaxHeight = 320, Focusable = false, BorderThickness = new Thickness(1) };
            list.SetResourceReference(Control.BackgroundProperty, EnvironmentColors.ToolWindowBackgroundBrushKey);
            list.SetResourceReference(Control.ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
            list.SetResourceReference(Control.BorderBrushProperty, EnvironmentColors.ToolWindowBorderBrushKey);
            Grid.SetRow(list, 1);
            grid.Children.Add(list);

            var ok = new Button { Content = okText, IsDefault = true, MinWidth = 90, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 8, 0) };
            ok.Click += (s, e) => window.DialogResult = true;
            var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 90, Padding = new Thickness(12, 4, 12, 4) };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            Grid.SetRow(buttons, 2);
            grid.Children.Add(buttons);

            window.Content = grid;
            window.Loaded += (s, e) => ok.Focus();
            return window.ShowModal() == true;
        }
    }
}
