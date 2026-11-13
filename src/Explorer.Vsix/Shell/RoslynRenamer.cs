using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Rename;
using Microsoft.VisualStudio.ComponentModelHost;
using Microsoft.VisualStudio.LanguageServices;
using Microsoft.VisualStudio.Shell;

namespace Explorer.Vsix.Shell
{
    /// <summary>
    /// Renames a C# file through Visual Studio's own refactoring engine (the same one Solution Explorer uses): the file
    /// is renamed, the type that matches the file name is renamed with it, and every reference is updated. Uses the
    /// workspace Visual Studio already has loaded, so no second compiler workspace is created.
    /// </summary>
    internal static class RoslynRenamer
    {
        private static readonly StringBuilder Trace = new StringBuilder();

        /// <summary>What happened in the last renames, for diagnosing (shown by the debug self-test).</summary>
        public static string LastTrace { get { lock (Trace) return Trace.ToString(); } }

        private static void Log(string line)
        {
            lock (Trace) Trace.AppendLine(DateTime.Now.ToString("HH:mm:ss.fff") + "  " + line);
        }

        /// <summary>
        /// True when the workspace did the rename (the caller must not touch the file). False when it could not be done
        /// before anything changed: the file is not part of a loaded C# project. The caller then renames on disk.
        /// </summary>
        public static async Task<bool> TryRenameAsync(string path, string newFileName, CancellationToken ct)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(ct);
            try
            {
                if (!(Package.GetGlobalService(typeof(SComponentModel)) is IComponentModel components)) { Log("no component model"); return false; }
                var workspace = components.GetService<VisualStudioWorkspace>();

                // Visual Studio can refuse a change while it is still busy with the previous one (a rename right
                // after another rename), so retry on a fresh solution a few times before giving up.
                var applied = false;
                for (var attempt = 1; attempt <= 6 && !applied; attempt++)
                {
                    var solution = workspace.CurrentSolution;
                    var ids = solution.GetDocumentIdsWithFilePath(path);
                    if (ids.IsEmpty) { Log("not in workspace: " + path + " (projects loaded: " + solution.Projects.Count() + ")"); return false; }
                    var document = solution.GetDocument(ids[0]);
                    if (document == null) { Log("no document: " + path); return false; }

                    var actions = await Renamer.RenameDocumentAsync(document, default(DocumentRenameOptions), newFileName, null, ct);
                    var updated = await actions.UpdateSolutionAsync(solution, ct);
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(ct);
                    applied = workspace.TryApplyChanges(updated);
                    Log("renamed " + Path.GetFileName(path) + " -> " + newFileName + ": TryApplyChanges=" + applied + " (attempt " + attempt + ")");
                    if (!applied) await Task.Delay(400, ct);
                }
                if (!applied) return false;

                // The project system moves the file shortly after the change is applied; wait for it so the next
                // step sees the final state.
                var target = Path.Combine(Path.GetDirectoryName(path) ?? "", newFileName);
                for (var i = 0; i < 40; i++)
                {
                    if (File.Exists(target) && !File.Exists(path)) { Log("  file at new path after " + i * 100 + " ms"); return true; }
                    await Task.Delay(100, ct);
                }
                Log("  file not at the new path after 4 s (old exists=" + File.Exists(path) + ", new exists=" + File.Exists(target) + ")");
                return true; // the workspace owns this change now; do not also move the file ourselves
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                Log("failed for " + Path.GetFileName(path) + ": " + ex.GetType().Name + ": " + ex.Message);
                ActivityLog.TryLogWarning("SolutionExplorerPlus", "Roslyn rename failed for " + path + ": " + ex.Message);
                return false;
            }
        }
    }
}
