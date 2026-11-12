using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace Explorer.Core.Indexing
{
    /// <summary>Walks folders on disk and builds a <see cref="FileIndex"/>. Noise folders are never entered.</summary>
    public sealed class IndexBuilder
    {
        public static readonly string[] DefaultNoise =
            { "bin", "obj", "node_modules", ".git", ".vs", "packages", "TestResults", ".idea" };

        private readonly HashSet<string> _noise;

        public IndexBuilder(IEnumerable<string>? noise = null)
        {
            _noise = new HashSet<string>(noise ?? DefaultNoise, StringComparer.OrdinalIgnoreCase);
        }

        public FileIndex Build(IEnumerable<string> roots, CancellationToken ct = default)
        {
            var dirNames = new List<string>();
            var dirParent = new List<int>();
            var fileNames = new List<string>();
            var fileDir = new List<int>();

            var stack = new Stack<int>();
            var fullPaths = new List<string>(); // parallel to dirNames, only needed while walking

            foreach (var root in roots)
            {
                if (!Directory.Exists(root)) continue;
                var full = Path.GetFullPath(root).TrimEnd('\\');
                dirNames.Add(full);
                dirParent.Add(-1);
                fullPaths.Add(full);
                stack.Push(dirNames.Count - 1);

                while (stack.Count > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    var dir = stack.Pop();
                    var path = fullPaths[dir];
                    try
                    {
                        foreach (var sub in Directory.EnumerateDirectories(path))
                        {
                            var name = Path.GetFileName(sub);
                            if (_noise.Contains(name)) continue;
                            dirNames.Add(name);
                            dirParent.Add(dir);
                            fullPaths.Add(sub);
                            stack.Push(dirNames.Count - 1);
                        }
                        foreach (var file in Directory.EnumerateFiles(path))
                        {
                            fileNames.Add(Path.GetFileName(file));
                            fileDir.Add(dir);
                        }
                    }
                    catch (UnauthorizedAccessException) { }
                    catch (DirectoryNotFoundException) { }
                    catch (IOException) { }
                }
                // Release the temporary full paths of this root; only names are kept in the index.
                for (var i = 0; i < fullPaths.Count; i++) fullPaths[i] = string.Empty;
            }

            return new FileIndex(dirNames.ToArray(), dirParent.ToArray(), fileNames.ToArray(), fileDir.ToArray());
        }
    }
}
