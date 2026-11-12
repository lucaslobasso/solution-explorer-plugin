using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Explorer.Core.Model
{
    public enum NodeKind { SolutionFolder, Project, Folder, File }

    /// <summary>
    /// One row in the explorer. Solution folders and projects come from the solution file; folders and
    /// files are listed lazily from disk, so nothing is held for parts of the tree you never open.
    /// </summary>
    public sealed class ExplorerNode
    {
        private readonly List<ExplorerNode>? _static;   // solution folders: fixed children from the .sln
        private readonly Func<string, IReadOnlyList<ExplorerNode>>? _lister;
        private IReadOnlyList<ExplorerNode>? _cache;

        private ExplorerNode(NodeKind kind, string name, string? path, List<ExplorerNode>? fixedChildren,
            Func<string, IReadOnlyList<ExplorerNode>>? lister)
        {
            Kind = kind; Name = name; FullPath = path; _static = fixedChildren; _lister = lister;
        }

        public NodeKind Kind { get; }
        public string Name { get; }
        /// <summary>Full path on disk; null for solution folders (they only exist in the solution file).</summary>
        public string? FullPath { get; }
        public bool IsContainer => Kind != NodeKind.File;
        public ExplorerNode? Parent { get; internal set; }

        public static ExplorerNode SolutionFolder(string name, List<ExplorerNode> children) =>
            new ExplorerNode(NodeKind.SolutionFolder, name, null, children, null);

        public static ExplorerNode Project(string name, string projectFile, Func<string, IReadOnlyList<ExplorerNode>> lister) =>
            new ExplorerNode(NodeKind.Project, name, projectFile, null, lister);

        public static ExplorerNode Folder(string name, string path, Func<string, IReadOnlyList<ExplorerNode>> lister) =>
            new ExplorerNode(NodeKind.Folder, name, path, null, lister);

        public static ExplorerNode File(string name, string path) =>
            new ExplorerNode(NodeKind.File, name, path, null, null);

        /// <summary>Directory a project's files live in.</summary>
        public string? ContentDirectory => Kind == NodeKind.Project ? Path.GetDirectoryName(FullPath) : Kind == NodeKind.Folder ? FullPath : null;

        public IReadOnlyList<ExplorerNode> GetChildren()
        {
            if (_cache != null) return _cache;
            IReadOnlyList<ExplorerNode> result;
            if (_static != null) result = _static;
            else if (_lister != null && ContentDirectory != null) result = _lister(ContentDirectory);
            else result = Array.Empty<ExplorerNode>();
            foreach (var c in result) c.Parent = this;
            return _cache = result;
        }

        /// <summary>Forget the cached listing so the next <see cref="GetChildren"/> reads disk again.</summary>
        public void Invalidate()
        {
            if (_static == null) _cache = null;
        }
    }
}
