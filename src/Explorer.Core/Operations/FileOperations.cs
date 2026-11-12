using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Explorer.Core.Model;

namespace Explorer.Core.Operations
{
    public enum ClipboardMode { Copy, Cut }

    public enum FileChangeKind { Added, Removed }

    public readonly struct FileChange
    {
        public FileChange(string path, FileChangeKind kind, bool isDirectory) { Path = path; Kind = kind; IsDirectory = isDirectory; }
        public string Path { get; }
        public FileChangeKind Kind { get; }
        public bool IsDirectory { get; }
    }

    /// <summary>Implemented by the host to keep project files in sync (older, non-SDK projects list every file).</summary>
    public interface IProjectSync
    {
        void OnChanged(IReadOnlyList<FileChange> changes);
    }

    /// <summary>Implemented by the host: delete to the recycle bin.</summary>
    public interface IRecycleBin
    {
        void Delete(string path, bool isDirectory);
    }

    public sealed class PasteItem
    {
        public string Source { get; set; } = "";
        public string Target { get; set; } = "";
        public bool IsDirectory { get; set; }
        /// <summary>The target name was changed to avoid overwriting something.</summary>
        public bool Renamed { get; set; }
    }

    public sealed class PastePlan
    {
        public ClipboardMode Mode { get; set; }
        public string Destination { get; set; } = "";
        public List<PasteItem> Items { get; } = new List<PasteItem>();
        /// <summary>Things that will not be done and why (already in that folder, would copy a folder into itself, ...).</summary>
        public List<string> Skipped { get; } = new List<string>();
        public bool IsEmpty => Items.Count == 0;
    }

    public sealed class DeleteItem
    {
        public string Path { get; set; } = "";
        public bool IsDirectory { get; set; }
    }

    public sealed class DeletePlan
    {
        public List<DeleteItem> Items { get; } = new List<DeleteItem>();
        public List<string> Rejected { get; } = new List<string>();
        public bool IsEmpty => Items.Count == 0;
    }

    public sealed class OperationResult
    {
        public List<string> Done { get; } = new List<string>();
        public List<string> Failed { get; } = new List<string>();
        public bool Success => Failed.Count == 0;
    }

    /// <summary>Planning and doing the file operations. Plans are shown to the user for confirmation first.</summary>
    public static class FileOperations
    {
        public static PastePlan PlanPaste(ClipboardMode mode, IEnumerable<string> sources, string destinationDirectory)
        {
            var plan = new PastePlan { Mode = mode, Destination = destinationDirectory };
            var dest = destinationDirectory.TrimEnd('\\');
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var source in sources.Select(s => s.TrimEnd('\\')).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var isDir = Directory.Exists(source);
                if (!isDir && !File.Exists(source)) { plan.Skipped.Add(Path.GetFileName(source) + ": it no longer exists."); continue; }
                var name = Path.GetFileName(source);

                if (isDir && (string.Equals(dest, source, StringComparison.OrdinalIgnoreCase) ||
                              dest.StartsWith(source + "\\", StringComparison.OrdinalIgnoreCase)))
                {
                    plan.Skipped.Add(name + ": a folder cannot be placed inside itself.");
                    continue;
                }

                var sameFolder = string.Equals(Path.GetDirectoryName(source), dest, StringComparison.OrdinalIgnoreCase);
                if (mode == ClipboardMode.Cut && sameFolder) { plan.Skipped.Add(name + ": already in this folder."); continue; }

                var target = dest + "\\" + name;
                var renamed = false;
                if (File.Exists(target) || Directory.Exists(target) || taken.Contains(target))
                {
                    target = UniqueName(dest, name, isDir, taken);
                    renamed = true;
                }
                taken.Add(target);
                plan.Items.Add(new PasteItem { Source = source, Target = target, IsDirectory = isDir, Renamed = renamed });
            }
            return plan;
        }

        /// <summary>"Report.cs" -> "Report - Copy.cs" -> "Report - Copy (2).cs" ...</summary>
        public static string UniqueName(string directory, string name, bool isDirectory, ISet<string>? alsoTaken = null)
        {
            var stem = isDirectory ? name : Path.GetFileNameWithoutExtension(name);
            var ext = isDirectory ? "" : Path.GetExtension(name);
            for (var i = 1; i < 10000; i++)
            {
                var candidate = directory + "\\" + stem + " - Copy" + (i == 1 ? "" : " (" + i + ")") + ext;
                if (!File.Exists(candidate) && !Directory.Exists(candidate) && (alsoTaken == null || !alsoTaken.Contains(candidate))) return candidate;
            }
            throw new IOException("No free name for " + name);
        }

        public static OperationResult ApplyPaste(PastePlan plan, IProjectSync? sync = null)
        {
            var result = new OperationResult();
            var changes = new List<FileChange>();
            foreach (var item in plan.Items)
            {
                try
                {
                    if (plan.Mode == ClipboardMode.Copy)
                    {
                        if (item.IsDirectory) CopyDirectory(item.Source, item.Target); else File.Copy(item.Source, item.Target);
                        changes.Add(new FileChange(item.Target, FileChangeKind.Added, item.IsDirectory));
                    }
                    else
                    {
                        if (item.IsDirectory)
                        {
                            try { Directory.Move(item.Source, item.Target); }
                            catch (IOException) { CopyDirectory(item.Source, item.Target); Directory.Delete(item.Source, true); }
                        }
                        else File.Move(item.Source, item.Target);
                        changes.Add(new FileChange(item.Source, FileChangeKind.Removed, item.IsDirectory));
                        changes.Add(new FileChange(item.Target, FileChangeKind.Added, item.IsDirectory));
                    }
                    result.Done.Add(item.Target);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    result.Failed.Add(Path.GetFileName(item.Source) + ": " + ex.Message);
                }
            }
            if (changes.Count > 0) sync?.OnChanged(changes);
            return result;
        }

        public static void CopyDirectory(string source, string target)
        {
            Directory.CreateDirectory(target);
            foreach (var f in Directory.EnumerateFiles(source)) File.Copy(f, Path.Combine(target, Path.GetFileName(f)));
            foreach (var d in Directory.EnumerateDirectories(source)) CopyDirectory(d, Path.Combine(target, Path.GetFileName(d)));
        }

        /// <summary>Only files and folders can be deleted here; projects and solution folders are removed from the solution, not from disk.</summary>
        public static DeletePlan PlanDelete(IEnumerable<ExplorerNode> nodes)
        {
            var plan = new DeletePlan();
            var paths = new List<(string path, bool dir)>();
            foreach (var n in nodes)
            {
                if ((n.Kind == NodeKind.File || n.Kind == NodeKind.Folder) && n.FullPath != null) paths.Add((n.FullPath, n.Kind == NodeKind.Folder));
                else plan.Rejected.Add(n.Name + ": " + (n.Kind == NodeKind.Project ? "a project is removed from the solution, not deleted here." : "a solution folder only exists in the solution file."));
            }
            // A folder and something inside it: deleting the folder covers the inner one.
            foreach (var (path, dir) in paths.OrderBy(p => p.path.Length))
            {
                if (plan.Items.Any(i => i.IsDirectory && path.StartsWith(i.Path.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))) continue;
                plan.Items.Add(new DeleteItem { Path = path, IsDirectory = dir });
            }
            return plan;
        }

        public static OperationResult ApplyDelete(DeletePlan plan, IRecycleBin bin, IProjectSync? sync = null)
        {
            var result = new OperationResult();
            var changes = new List<FileChange>();
            foreach (var item in plan.Items)
            {
                try
                {
                    bin.Delete(item.Path, item.IsDirectory);
                    changes.Add(new FileChange(item.Path, FileChangeKind.Removed, item.IsDirectory));
                    result.Done.Add(item.Path);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is OperationCanceledException)
                {
                    result.Failed.Add(Path.GetFileName(item.Path) + ": " + ex.Message);
                }
            }
            if (changes.Count > 0) sync?.OnChanged(changes);
            return result;
        }

        /// <summary>Create the folders and file from a plan. Content is written as UTF-8 with a byte order mark, like Visual Studio does.</summary>
        public static OperationResult ApplyCreate(NewItemPlan plan, IProjectSync? sync = null)
        {
            var result = new OperationResult();
            if (!plan.IsValid) { result.Failed.Add(plan.Error!); return result; }
            var changes = new List<FileChange>();
            try
            {
                foreach (var d in plan.DirectoriesToCreate) { Directory.CreateDirectory(d); }
                if (plan.IsFolder) Directory.CreateDirectory(plan.Path);
                else File.WriteAllText(plan.Path, plan.Content, new System.Text.UTF8Encoding(true));
                changes.Add(new FileChange(plan.Path, FileChangeKind.Added, plan.IsFolder));
                result.Done.Add(plan.Path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                result.Failed.Add(ex.Message);
            }
            if (changes.Count > 0 && result.Success) sync?.OnChanged(changes);
            return result;
        }
    }
}
