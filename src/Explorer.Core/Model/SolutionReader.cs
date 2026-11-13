using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Explorer.Core.Model
{
    /// <summary>The solution's own structure, without any file listing: top-level nodes plus every project.</summary>
    public sealed class SolutionModel
    {
        public SolutionModel(string path, IReadOnlyList<ExplorerNode> roots, IReadOnlyList<ExplorerNode> projects)
        {
            Path = path; Roots = roots; Projects = projects;
        }
        public string Path { get; }
        public string Directory => System.IO.Path.GetDirectoryName(Path) ?? "";
        public string Name => System.IO.Path.GetFileNameWithoutExtension(Path);
        public IReadOnlyList<ExplorerNode> Roots { get; }
        public IReadOnlyList<ExplorerNode> Projects { get; }

        /// <summary>
        /// Folders to index: every project directory, with directories nested inside another root dropped.
        /// Also includes the solution directory itself when no project lives above it, so solution-level
        /// files (docs, scripts) are searchable.
        /// </summary>
        public IReadOnlyList<string> ContentRoots()
        {
            var dirs = Projects.Select(p => p.ContentDirectory)
                .Where(d => !string.IsNullOrEmpty(d)).Select(d => d!.TrimEnd('\\'))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(d => d.Length).ToList();
            var roots = new List<string>();
            foreach (var d in dirs)
            {
                if (!roots.Any(r => d.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase))) roots.Add(d);
            }
            return roots;
        }
    }

    /// <summary>Reads .sln and .slnx files directly (PLAN.md 2.3): cheap, host-free and testable.</summary>
    public static class SolutionReader
    {
        private const string SolutionFolderType = "{2150E333-8FDC-42A3-9474-1A3956D46DE8}";
        private static readonly Regex ProjectLine = new Regex(
            "^Project\\(\"(?<type>\\{[^}]+\\})\"\\)\\s*=\\s*\"(?<name>[^\"]*)\"\\s*,\\s*\"(?<path>[^\"]*)\"\\s*,\\s*\"(?<id>\\{[^}]+\\})\"",
            RegexOptions.Compiled);
        private static readonly Regex NestedLine = new Regex(
            "^\\s*(?<child>\\{[^}]+\\})\\s*=\\s*(?<parent>\\{[^}]+\\})\\s*$", RegexOptions.Compiled);

        public static SolutionModel Load(string solutionPath, DirectoryLister lister)
        {
            var ext = System.IO.Path.GetExtension(solutionPath);
            return ext.Equals(".slnx", StringComparison.OrdinalIgnoreCase)
                ? LoadSlnx(solutionPath, lister)
                : LoadSln(solutionPath, lister);
        }

        // ---- .sln -----------------------------------------------------------------------------

        private static SolutionModel LoadSln(string path, DirectoryLister lister)
        {
            var dir = System.IO.Path.GetDirectoryName(path) ?? "";
            var entries = new Dictionary<string, (string type, string name, string rel)>(StringComparer.OrdinalIgnoreCase);
            var order = new List<string>();
            var nested = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var inNested = false;

            foreach (var line in File.ReadLines(path))
            {
                var m = ProjectLine.Match(line);
                if (m.Success)
                {
                    var id = m.Groups["id"].Value;
                    entries[id] = (m.Groups["type"].Value, m.Groups["name"].Value, m.Groups["path"].Value);
                    order.Add(id);
                    continue;
                }
                var t = line.Trim();
                if (t.StartsWith("GlobalSection(NestedProjects)", StringComparison.Ordinal)) { inNested = true; continue; }
                if (inNested)
                {
                    if (t.StartsWith("EndGlobalSection", StringComparison.Ordinal)) { inNested = false; continue; }
                    var n = NestedLine.Match(line);
                    if (n.Success) nested[n.Groups["child"].Value] = n.Groups["parent"].Value;
                }
            }

            var nodes = new Dictionary<string, ExplorerNode>(StringComparer.OrdinalIgnoreCase);
            var childLists = new Dictionary<string, List<ExplorerNode>>(StringComparer.OrdinalIgnoreCase);
            var projects = new List<ExplorerNode>();

            foreach (var id in order)
            {
                var (type, name, rel) = entries[id];
                if (type.Equals(SolutionFolderType, StringComparison.OrdinalIgnoreCase))
                {
                    var kids = new List<ExplorerNode>();
                    childLists[id] = kids;
                    nodes[id] = ExplorerNode.SolutionFolder(name, kids);
                }
                else
                {
                    var full = System.IO.Path.GetFullPath(System.IO.Path.Combine(dir, rel.Replace('/', '\\')));
                    var node = ExplorerNode.Project(name, full, lister.List);
                    nodes[id] = node;
                    projects.Add(node);
                }
            }

            var roots = new List<ExplorerNode>();
            foreach (var id in order)
            {
                if (nested.TryGetValue(id, out var parent) && childLists.TryGetValue(parent, out var siblings))
                    siblings.Add(nodes[id]);
                else
                    roots.Add(nodes[id]);
            }
            foreach (var kids in childLists.Values) SortSolutionLevel(kids);
            SortSolutionLevel(roots);
            return new SolutionModel(path, roots, projects);
        }

        // ---- .slnx ----------------------------------------------------------------------------

        private static SolutionModel LoadSlnx(string path, DirectoryLister lister)
        {
            var dir = System.IO.Path.GetDirectoryName(path) ?? "";
            var doc = XDocument.Load(path);
            var root = doc.Root ?? throw new InvalidDataException("Empty .slnx");
            var projects = new List<ExplorerNode>();
            var folders = new Dictionary<string, List<ExplorerNode>>(StringComparer.OrdinalIgnoreCase);
            var rootNodes = new List<ExplorerNode>();

            List<ExplorerNode> ListFor(string folderPath)
            {
                // folderPath like "/src/api/" -> ensure each level exists, return the innermost child list.
                var parts = folderPath.Trim('/').Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
                var current = rootNodes;
                var acc = "/";
                foreach (var part in parts)
                {
                    acc += part + "/";
                    if (!folders.TryGetValue(acc, out var kids))
                    {
                        kids = new List<ExplorerNode>();
                        folders[acc] = kids;
                        current.Add(ExplorerNode.SolutionFolder(part, kids));
                    }
                    current = kids;
                }
                return current;
            }

            void AddProject(XElement el, List<ExplorerNode> into)
            {
                var rel = (string?)el.Attribute("Path");
                if (string.IsNullOrEmpty(rel)) return;
                var full = System.IO.Path.GetFullPath(System.IO.Path.Combine(dir, rel!.Replace('/', '\\')));
                var node = ExplorerNode.Project(System.IO.Path.GetFileNameWithoutExtension(full), full, lister.List);
                into.Add(node);
                projects.Add(node);
            }

            foreach (var el in root.Elements())
            {
                if (el.Name.LocalName == "Folder")
                {
                    var kids = ListFor((string?)el.Attribute("Name") ?? "/");
                    foreach (var p in el.Elements().Where(e => e.Name.LocalName == "Project")) AddProject(p, kids);
                }
                else if (el.Name.LocalName == "Project")
                {
                    AddProject(el, rootNodes);
                }
            }
            foreach (var kids in folders.Values) SortSolutionLevel(kids);
            SortSolutionLevel(rootNodes);
            return new SolutionModel(path, rootNodes, projects);
        }

        /// <summary>Solution folders first, then projects, each alphabetical (Visual Studio's own order).</summary>
        private static void SortSolutionLevel(List<ExplorerNode> nodes)
        {
            var sorted = nodes
                .OrderBy(n => n.Kind == NodeKind.SolutionFolder ? 0 : 1)
                .ThenBy(n => n.Name, StringComparer.OrdinalIgnoreCase).ToList();
            nodes.Clear();
            nodes.AddRange(sorted);
        }
    }
}
