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

        public DirectoryLister(IEnumerable<string> noise)
        {
            _noise = new HashSet<string>(noise, StringComparer.OrdinalIgnoreCase);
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
                foreach (var d in dirs) result.Add(ExplorerNode.Folder(d.name, d.path, List));

                var files = Directory.EnumerateFiles(directory)
                    .Select(p => (name: Path.GetFileName(p), path: p))
                    .OrderBy(f => f.name, StringComparer.OrdinalIgnoreCase);
                foreach (var f in files) result.Add(ExplorerNode.File(f.name, f.path));
            }
            catch (UnauthorizedAccessException) { }
            catch (DirectoryNotFoundException) { }
            catch (IOException) { }
            return result;
        }
    }
}
