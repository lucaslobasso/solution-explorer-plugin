using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EnvDTE;
using EnvDTE80;
using Explorer.Core;
using Explorer.Core.Operations;
using Microsoft.VisualStudio.Shell;

namespace Explorer.Vsix.Shell
{
    /// <summary>
    /// SDK-style projects pick files up by globbing, so nothing is needed. Older projects list every file in the
    /// .csproj, so added and removed files are reported to the project system through Visual Studio's automation model.
    /// </summary>
    internal sealed class DteProjectSync : IProjectSync
    {
        private const string SolutionFolderKind = "{66A26720-8FB5-11D2-AA7E-00C04F688DDE}";
        private readonly Func<ExplorerSession?> _session;

        public DteProjectSync(Func<ExplorerSession?> session) => _session = session;

        public void OnChanged(IReadOnlyList<FileChange> changes)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var session = _session();
            var dte = Package.GetGlobalService(typeof(DTE)) as DTE2;
            if (session == null || dte == null) return;

            foreach (var change in changes)
            {
                try
                {
                    var owner = session.Solution.Projects
                        .Where(p => p.ContentDirectory != null && change.Path.StartsWith(p.ContentDirectory.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(p => p.ContentDirectory!.Length).FirstOrDefault();
                    if (owner?.FullPath == null) continue;
                    if (ProjectInfo.Read(owner.FullPath).IsSdkStyle) continue;

                    if (change.Kind == FileChangeKind.Added)
                    {
                        var project = FindProject(dte, owner.FullPath);
                        if (project == null) continue;
                        if (change.IsDirectory) project.ProjectItems.AddFromDirectory(change.Path);
                        else project.ProjectItems.AddFromFile(change.Path);
                    }
                    else
                    {
                        dte.Solution.FindProjectItem(change.Path)?.Remove();
                    }
                }
                catch (Exception ex)
                {
                    ActivityLog.TryLogWarning("SolutionExplorerPlus", "Could not update the project for " + change.Path + ": " + ex.Message);
                }
            }
        }

        private static Project? FindProject(DTE2 dte, string projectFile)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            foreach (Project p in dte.Solution.Projects)
            {
                var found = Search(p, projectFile);
                if (found != null) return found;
            }
            return null;
        }

        private static Project? Search(Project? project, string projectFile)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (project == null) return null;
            if (project.Kind == SolutionFolderKind)
            {
                foreach (ProjectItem item in project.ProjectItems)
                {
                    var found = Search(item.SubProject, projectFile);
                    if (found != null) return found;
                }
                return null;
            }
            try { return string.Equals(project.FullName, projectFile, StringComparison.OrdinalIgnoreCase) ? project : null; }
            catch { return null; }
        }
    }
}
