using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Explorer.Core.Rules;

namespace Explorer.Core.Operations
{
    public sealed class NewItemPlan
    {
        public bool IsFolder { get; set; }
        /// <summary>Full path of the file or folder to create.</summary>
        public string Path { get; set; } = "";
        /// <summary>Folders that do not exist yet, outermost first (includes the folder itself for a new folder).</summary>
        public List<string> DirectoriesToCreate { get; } = new List<string>();
        public string Content { get; set; } = "";
        public string? Error { get; set; }
        public bool IsValid => Error == null;
    }

    /// <summary>
    /// "Customers/Dto/CustomerDto.cs" creates the missing folders and a file that starts with the right namespace and
    /// type: an interface for I-prefixed names or roles marked newFile=interface, otherwise a class (spec section 5).
    /// </summary>
    public static class NewItemPlanner
    {
        private static readonly Regex FileScoped = new Regex(@"^\s*namespace\s+[\w.]+\s*;", RegexOptions.Multiline | RegexOptions.Compiled);
        private static readonly Regex BlockScoped = new Regex(@"^\s*namespace\s+[\w.]+\s*\r?\n?\s*\{", RegexOptions.Multiline | RegexOptions.Compiled);

        public static NewItemPlan Plan(string baseDirectory, string input, bool isFolder, ProjectInfo? project, NameRuleSet? rules)
        {
            var plan = new NewItemPlan { IsFolder = isFolder };
            input = (input ?? "").Trim();
            if (input.Length == 0) { plan.Error = "Type a name."; return plan; }

            var segments = input.Replace('/', '\\').Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0) { plan.Error = "Type a name."; return plan; }
            foreach (var s in segments)
            {
                if (s == "." || s == "..") { plan.Error = "\"" + s + "\" is not allowed in a path."; return plan; }
                if (s.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) { plan.Error = "\"" + s + "\" has characters that cannot be used in a name."; return plan; }
                if (s.EndsWith(".") || s.EndsWith(" ")) { plan.Error = "\"" + s + "\" cannot end with a dot or a space."; return plan; }
            }

            // A bare file name in a C# project becomes a .cs file ("Customer" -> Customer.cs).
            if (!isFolder && project != null && project.IsCSharp)
            {
                var last = segments[segments.Length - 1];
                if (last.IndexOf('.') < 0) segments[segments.Length - 1] = last + ".cs";
            }

            var current = baseDirectory.TrimEnd('\\');
            var folderCount = isFolder ? segments.Length : segments.Length - 1;
            for (var i = 0; i < folderCount; i++)
            {
                current = current + "\\" + segments[i];
                if (!Directory.Exists(current)) plan.DirectoriesToCreate.Add(current);
            }

            plan.Path = isFolder ? current : current + "\\" + segments[segments.Length - 1];
            if (isFolder)
            {
                if (Directory.Exists(plan.Path)) plan.Error = "A folder named \"" + segments[segments.Length - 1] + "\" already exists.";
                return plan;
            }

            if (File.Exists(plan.Path) || Directory.Exists(plan.Path)) { plan.Error = "\"" + segments[segments.Length - 1] + "\" already exists."; return plan; }
            if (plan.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                plan.Content = CSharpContent(plan.Path, project, rules);
            return plan;
        }

        private static string CSharpContent(string filePath, ProjectInfo? project, NameRuleSet? rules)
        {
            var fileName = Path.GetFileName(filePath);
            var typeName = Identifier(Path.GetFileNameWithoutExtension(fileName));
            var shape = Shape(fileName, rules);
            var ns = Namespace(Path.GetDirectoryName(filePath) ?? "", project);
            var fileScoped = DetectFileScoped(Path.GetDirectoryName(filePath) ?? "", project);

            var nl = "\r\n";
            var sb = new StringBuilder();
            if (ns == null)
            {
                sb.Append("public ").Append(shape).Append(' ').Append(typeName).Append(nl).Append('{').Append(nl).Append('}').Append(nl);
            }
            else if (fileScoped)
            {
                sb.Append("namespace ").Append(ns).Append(';').Append(nl).Append(nl)
                  .Append("public ").Append(shape).Append(' ').Append(typeName).Append(nl).Append('{').Append(nl).Append('}').Append(nl);
            }
            else
            {
                sb.Append("namespace ").Append(ns).Append(nl).Append('{').Append(nl)
                  .Append("    public ").Append(shape).Append(' ').Append(typeName).Append(nl).Append("    {").Append(nl).Append("    }").Append(nl)
                  .Append('}').Append(nl);
            }
            return sb.ToString();
        }

        /// <summary>class, interface or enum for a new file (by role first, then by the I-prefix convention).</summary>
        public static string Shape(string fileName, NameRuleSet? rules)
        {
            var match = rules?.Match(fileName);
            if (match != null)
            {
                var shape = rules!.NewFileShape(match.Value.RoleId);
                if (!string.IsNullOrEmpty(shape)) return shape!;
            }
            var stem = Path.GetFileNameWithoutExtension(fileName);
            if (stem.Length > 1 && stem[0] == 'I' && char.IsUpper(stem[1])) return "interface";
            if (stem.EndsWith("Enum", StringComparison.Ordinal)) return "enum";
            return "class";
        }

        /// <summary>Root namespace plus the folders between the project folder and the file; null outside any project.</summary>
        public static string? Namespace(string fileDirectory, ProjectInfo? project)
        {
            if (project == null) return null;
            var root = project.Directory.TrimEnd('\\');
            var dir = fileDirectory.TrimEnd('\\');
            var parts = new List<string> { project.RootNamespace };
            if (dir.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase))
                parts.AddRange(dir.Substring(root.Length + 1).Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries).Select(Identifier));
            else if (!string.Equals(dir, root, StringComparison.OrdinalIgnoreCase)) return project.RootNamespace;
            return string.Join(".", parts);
        }

        /// <summary>Follow the surrounding code: file-scoped when siblings use "namespace X;", block when they use braces.</summary>
        public static bool DetectFileScoped(string directory, ProjectInfo? project)
        {
            foreach (var dir in new[] { directory, project?.Directory })
            {
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;
                try
                {
                    foreach (var f in Directory.EnumerateFiles(dir!, "*.cs").Take(6))
                    {
                        var text = File.ReadAllText(f);
                        if (FileScoped.IsMatch(text)) return true;
                        if (BlockScoped.IsMatch(text)) return false;
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return true; // modern default
        }

        private static string Identifier(string s)
        {
            var sb = new StringBuilder();
            foreach (var c in s) sb.Append(char.IsLetterOrDigit(c) || c == '_' ? c : '_');
            if (sb.Length == 0) return "_";
            if (char.IsDigit(sb[0])) sb.Insert(0, '_');
            return sb.ToString();
        }
    }
}
