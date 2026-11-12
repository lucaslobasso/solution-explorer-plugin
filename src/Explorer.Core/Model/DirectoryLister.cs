using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Explorer.Core.Model
{
    /// <summary>Lists one directory for the explorer: folders first, then files, both sorted by name; noise hidden.</summary>
    public sealed class DirectoryLister
    {
        private readonly HashSet<string> _noise;
        private readonly Func<string, bool, string?>? _badge;

        /// <param name="badge">Optional: returns the git marker for (full path, is directory).</param>
        public DirectoryLister(IEnumerable<string> noise, Func<string, bool, string?>? badge = null)
        {
            _noise = new HashSet<string>(noise, StringComparer.OrdinalIgnoreCase);
            _badge = badge;
        }

        public IReadOnlyList<ExplorerNode> List(string directory)
        {
            var result = new List<ExplorerNode>();
            try
            {
                var dirs = Directory.EnumerateDirectories(directory)
                    .Select(p => (name: Path.GetFileName(p), path: p))
                    .Where(d => !_noise.Contains(d.name))
                    .OrderBy(d => d.name, StringComparer.OrdinalIgnoreCase);
                foreach (var d in dirs)
                {
                    var node = ExplorerNode.Folder(d.name, d.path, List);
                    node.Badge = _badge?.Invoke(d.path, true);
                    result.Add(node);
                }

                var files = Directory.EnumerateFiles(directory)
                    .Select(p => (name: Path.GetFileName(p), path: p))
                    .OrderBy(f => f.name, StringComparer.OrdinalIgnoreCase);
                foreach (var f in files)
                {
                    var node = ExplorerNode.File(f.name, f.path);
                    node.Badge = _badge?.Invoke(f.path, false);
                    result.Add(node);
                }
            }
            catch (UnauthorizedAccessException) { }
            catch (DirectoryNotFoundException) { }
            catch (IOException) { }
            return result;
        }
    }
}
