using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Explorer.Core.Model;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.OLE.Interop;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace Explorer.Vsix.Shell
{
    /// <summary>
    /// Shows Visual Studio's own item menu for a row (spec section 5, "everything else goes through Visual Studio's menu"):
    /// build, set as startup project, manage NuGet, properties, and whatever other extensions add, exactly as in the
    /// built-in Solution Explorer. The row is first published as the shell's current selection, so the commands act on it.
    /// </summary>
    internal static class VsContextMenu
    {
        public sealed class Result
        {
            public bool Shown;
            public string? Problem;
            public string? Kind;
        }

        /// <summary>Finds the project hierarchy that owns a path (the .csproj itself for a project row).</summary>
        internal static bool TryResolve(string path, bool isProject, IEnumerable<ExplorerNode> projects, out IVsHierarchy? hierarchy, out uint itemId)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            hierarchy = null; itemId = VSConstants.VSITEMID_NIL;
            if (!(Package.GetGlobalService(typeof(SVsSolution)) is IVsSolution solution)) return false;

            var owner = isProject
                ? projects.FirstOrDefault(p => string.Equals(p.FullPath, path, StringComparison.OrdinalIgnoreCase))
                : projects.Where(p => p.ContentDirectory != null && (path.TrimEnd('\\') + "\\").StartsWith(p.ContentDirectory.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                          .OrderByDescending(p => p.ContentDirectory!.Length).FirstOrDefault();
            if (owner?.FullPath == null) return false;

            var flags = (uint)__VSENUMPROJFLAGS.EPF_LOADEDINSOLUTION;
            var none = Guid.Empty;
            if (solution.GetProjectEnum(flags, ref none, out var enumerator) != VSConstants.S_OK || enumerator == null) return false;

            var one = new IVsHierarchy[1];
            while (enumerator.Next(1, one, out var fetched) == VSConstants.S_OK && fetched == 1)
            {
                if (!(one[0] is IVsProject project)) continue;
                if (project.GetMkDocument(VSConstants.VSITEMID_ROOT, out var mk) != VSConstants.S_OK) continue;
                if (!string.Equals(mk, owner.FullPath, StringComparison.OrdinalIgnoreCase)) continue;

                hierarchy = one[0];
                if (isProject) { itemId = VSConstants.VSITEMID_ROOT; return true; }

                var pri = new VSDOCUMENTPRIORITY[1];
                if (project.IsDocumentInProject(path, out var found, pri, out var id) == VSConstants.S_OK && found != 0) { itemId = id; return true; }
                // Folders are not always reported by IsDocumentInProject; ask the hierarchy by canonical name.
                if (one[0].ParseCanonicalName(path, out id) == VSConstants.S_OK && id != VSConstants.VSITEMID_NIL) { itemId = id; return true; }
                return false;
            }
            return false;
        }

        public static Result Show(System.IServiceProvider pane, ExplorerNode node, IEnumerable<ExplorerNode> projects, int screenX, int screenY)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var result = new Result();
            if (node.FullPath == null || node.Kind == NodeKind.SolutionFolder) { result.Problem = "Solution folders have no menu here."; return result; }

            var isProject = node.Kind == NodeKind.Project;
            if (!TryResolve(node.FullPath, isProject, projects, out var hierarchy, out var itemId) || hierarchy == null)
            {
                result.Problem = "This item is not part of a loaded project, so Visual Studio has no menu for it.";
                return result;
            }

            // Make this row the selection the shell commands (Properties, Build, Set as Startup Project...) act on.
            if (pane.GetService(typeof(SVsTrackSelectionEx)) is IVsTrackSelectionEx track)
            {
                // The shell wants a raw IVsHierarchy pointer here (it takes its own reference).
                var pHier = System.Runtime.InteropServices.Marshal.GetComInterfaceForObject(hierarchy, typeof(IVsHierarchy));
                try { track.OnSelectChangeEx(pHier, itemId, null, IntPtr.Zero); }
                finally { System.Runtime.InteropServices.Marshal.Release(pHier); }
            }

            if (!(Package.GetGlobalService(typeof(SVsUIShell)) is IVsUIShell shell)) { result.Problem = "No shell."; return result; }
            var menu = isProject ? VsMenus.IDM_VS_CTXT_PROJNODE
                : node.Kind == NodeKind.Folder ? VsMenus.IDM_VS_CTXT_FOLDERNODE
                : VsMenus.IDM_VS_CTXT_ITEMNODE;
            result.Kind = isProject ? "project" : node.Kind == NodeKind.Folder ? "folder" : "item";

            var guid = VsMenus.guidSHLMainMenu;
            var at = new[] { new POINTS { x = (short)screenX, y = (short)screenY } };
            var hr = shell.ShowContextMenu(0, ref guid, menu, at, null);
            result.Shown = ErrorHandler.Succeeded(hr);
            if (!result.Shown) result.Problem = "ShowContextMenu failed: 0x" + hr.ToString("X8");
            return result;
        }
    }
}
