using System;
using System.Collections.Generic;
using System.Text;

namespace Explorer.Core.Indexing
{
    /// <summary>
    /// Immutable, compact snapshot of the files under one or more roots (PLAN.md 4.1).
    /// A directory table plus flat per-file arrays: no per-file objects, no lowercase copies,
    /// full paths are built on demand.
    /// </summary>
    public sealed class FileIndex
    {
        private readonly string[] _dirNames;   // roots hold their full path, others just their name
        private readonly int[] _dirParent;     // -1 for roots
        private readonly string[] _fileNames;
        private readonly int[] _fileDir;

        internal FileIndex(string[] dirNames, int[] dirParent, string[] fileNames, int[] fileDir)
        {
            _dirNames = dirNames;
            _dirParent = dirParent;
            _fileNames = fileNames;
            _fileDir = fileDir;
        }

        public static FileIndex Empty { get; } =
            new FileIndex(new string[0], new int[0], new string[0], new int[0]);

        public int FileCount => _fileNames.Length;
        public int DirectoryCount => _dirNames.Length;

        public string FileName(int file) => _fileNames[file];
        public int DirectoryOf(int file) => _fileDir[file];
        public string DirectoryName(int dir) => _dirNames[dir];
        public int ParentOf(int dir) => _dirParent[dir];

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
