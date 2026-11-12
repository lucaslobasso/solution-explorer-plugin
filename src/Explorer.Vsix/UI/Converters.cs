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
