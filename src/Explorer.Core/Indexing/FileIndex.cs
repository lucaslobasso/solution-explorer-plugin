using System;
using System.Collections.Generic;
using System.Text;

namespace Explorer.Core.Indexing
{
    /// <summary>
    /// Compact snapshot of the files under one or more roots (PLAN.md 4.1). A directory table plus flat per-file arrays:
    /// no per-file objects, no lowercase copies, full paths are built on demand. The file list never changes after
    /// the build; only the per-file kind (what a C# file declares) is filled in afterwards by the background scanner.
    /// </summary>
    public sealed class FileIndex
    {
        private readonly string[] _dirNames;   // roots hold their full path, others just their name
        private readonly int[] _dirParent;     // -1 for roots
        private readonly string[] _fileNames;
        private readonly int[] _fileDir;
        private readonly long[] _mtime;        // last write time (ticks, UTC): validates cached kinds
        private readonly int[] _size;
        private readonly byte[] _kind;         // CodeKind; written by one background scanner, read lock-free

        internal FileIndex(string[] dirNames, int[] dirParent, string[] fileNames, int[] fileDir, long[] mtime, int[] size)
        {
            _dirNames = dirNames;
            _dirParent = dirParent;
            _fileNames = fileNames;
            _fileDir = fileDir;
            _mtime = mtime;
            _size = size;
            _kind = new byte[fileNames.Length];
        }

        public static FileIndex Empty { get; } =
            new FileIndex(new string[0], new int[0], new string[0], new int[0], new long[0], new int[0]);

        public int FileCount => _fileNames.Length;
        public int DirectoryCount => _dirNames.Length;

        public string FileName(int file) => _fileNames[file];
        public int DirectoryOf(int file) => _fileDir[file];
        public string DirectoryName(int dir) => _dirNames[dir];
        public int ParentOf(int dir) => _dirParent[dir];
        public long ModifiedTicks(int file) => _mtime[file];
        public int Size(int file) => _size[file];

        public CodeKind KindOf(int file) => (CodeKind)_kind[file];
        internal void SetKind(int file, CodeKind kind) => _kind[file] = (byte)kind;

        /// <summary>Extension of a file name including the dot ("" when none).</summary>
        public string ExtensionOf(int file)
        {
            var name = _fileNames[file];
            var dot = name.LastIndexOf('.');
            return dot < 0 ? "" : name.Substring(dot);
        }

        /// <summary>Full path of a directory.</summary>
        public string DirectoryPath(int dir)
        {
            var parts = new List<string>(8);
            for (var d = dir; d >= 0; d = _dirParent[d]) parts.Add(_dirNames[d]);
            parts.Reverse();
            return string.Join("\\", parts).Replace("\\\\", "\\");
        }

        /// <summary>Folder name of the indexed root (usually the project folder) a file lives under.</summary>
        public string RootNameOf(int file)
        {
            var d = _fileDir[file];
            while (_dirParent[d] >= 0) d = _dirParent[d];
            var root = _dirNames[d].TrimEnd('\\', '/');
            var slash = root.LastIndexOfAny(new[] { '\\', '/' });
            return slash < 0 ? root : root.Substring(slash + 1);
        }

        /// <summary>Full path of a file.</summary>
        public string FilePath(int file) => Combine(DirectoryPath(_fileDir[file]), _fileNames[file]);

        /// <summary>Path of a file relative to its root, with forward slashes (used for matching and display).</summary>
        public string RelativePath(int file)
        {
            var sb = new StringBuilder();
            AppendRelativeDir(sb, _fileDir[file]);
            sb.Append(_fileNames[file]);
            return sb.ToString();
        }

        private void AppendRelativeDir(StringBuilder sb, int dir)
        {
            if (dir < 0 || _dirParent[dir] < 0) return; // root itself contributes nothing
            AppendRelativeDir(sb, _dirParent[dir]);
            sb.Append(_dirNames[dir]).Append('/');
        }

        private static string Combine(string dir, string name) =>
            dir.EndsWith("\\") ? dir + name : dir + "\\" + name;
    }
}
