using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows.Data;
using Explorer.Core.Model;
using Microsoft.VisualStudio.Imaging;
using Microsoft.VisualStudio.Imaging.Interop;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace Explorer.Vsix.UI
{
    /// <summary>Icons come from Visual Studio itself (nothing bundled), cached per extension.</summary>
    internal static class Icons
    {
        private static readonly Dictionary<string, ImageMoniker> Cache = new Dictionary<string, ImageMoniker>(StringComparer.OrdinalIgnoreCase);
        private static IVsImageService2? _service;

        public static ImageMoniker ForFile(string? path)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (string.IsNullOrEmpty(path)) return KnownMonikers.Document;
            var ext = Path.GetExtension(path);
            if (Cache.TryGetValue(ext, out var cached)) return cached;
            _service ??= Package.GetGlobalService(typeof(SVsImageService)) as IVsImageService2;
            var moniker = _service != null ? _service.GetImageMonikerForFile(path) : KnownMonikers.Document;
            Cache[ext] = moniker;
            return moniker;
        }
    }

    internal sealed class NodeIconConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!(value is ExplorerNode n)) return KnownMonikers.Document;
            switch (n.Kind)
            {
                case NodeKind.SolutionFolder: return KnownMonikers.FolderClosed;
                case NodeKind.Folder: return KnownMonikers.FolderClosed;
                default: return Icons.ForFile(n.FullPath);
            }
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }

    internal sealed class FileIconConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return Icons.ForFile(value as string);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }

    /// <summary>Colour of the git marker: amber modified, green added, red deleted, blue renamed, grey untracked.</summary>
    internal sealed class BadgeBrushConverter : IValueConverter
    {
        private static readonly System.Windows.Media.Brush Modified = Frozen(0xE2, 0xA9, 0x4B);
        private static readonly System.Windows.Media.Brush Added = Frozen(0x4F, 0xB8, 0x6B);
        private static readonly System.Windows.Media.Brush Deleted = Frozen(0xE0, 0x5A, 0x4F);
        private static readonly System.Windows.Media.Brush Renamed = Frozen(0x5B, 0x9B, 0xF0);
        private static readonly System.Windows.Media.Brush Untracked = Frozen(0x9A, 0x9A, 0xA0);
        private static readonly System.Windows.Media.Brush Conflict = Frozen(0xE0, 0x4F, 0xC0);

        private static System.Windows.Media.Brush Frozen(byte r, byte g, byte b)
        {
            var brush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            switch (value as string)
            {
                case "M": case "•": return Modified;
                case "A": return Added;
                case "D": return Deleted;
                case "R": return Renamed;
                case "!": return Conflict;
                default: return Untracked;
            }
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }

    /// <summary>"" stays empty, otherwise "filter: text" for the small label in a column header.</summary>
    internal sealed class FilterLabelConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var s = value as string;
            return string.IsNullOrEmpty(s) ? "" : "filter: " + s;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }
}
