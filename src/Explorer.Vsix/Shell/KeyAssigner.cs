using System;
using System.IO;
using System.Linq;
using EnvDTE;
using EnvDTE80;
using Microsoft.VisualStudio.Shell;

namespace Explorer.Vsix.Shell
{
    /// <summary>
    /// The one-time, click-to-confirm takeover of Ctrl+Alt+L (spec section 8). Nothing is rebound unless the
    /// user presses the button; the built-in command keeps working through the View menu.
    /// </summary>
    internal static class KeyAssigner
    {
        private const string Gesture = "Global::Ctrl+Alt+L";
        private const string RevealGesture = "Global::Ctrl+Alt+Shift+L";

        private static string MarkerPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SolutionExplorerPlugin", "keys-offered");

        public static bool WasOffered
        {
            get { try { return File.Exists(MarkerPath); } catch { return true; } }
        }

        public static void MarkOffered()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(MarkerPath)!);
                File.WriteAllText(MarkerPath, DateTime.UtcNow.ToString("o"));
            }
            catch { /* not being able to remember only means we offer again */ }
        }

        /// <summary>Returns null on success, otherwise a short reason.</summary>
        public static string? Assign()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                var dte = Package.GetGlobalService(typeof(DTE)) as DTE2;
                if (dte == null) return "Visual Studio automation is not available.";

                // 1. Free the key from the built-in Solution Explorer (it stays reachable from the View menu).
                var builtIn = dte.Commands.Item("View.SolutionExplorer", -1);
                var kept = ((object[])builtIn.Bindings)
                    .Select(b => b?.ToString() ?? "")
                    .Where(b => b.Length > 0 && !b.EndsWith("Ctrl+Alt+L", StringComparison.OrdinalIgnoreCase))
                    .Cast<object>().ToArray();
                builtIn.Bindings = kept;

                // 2. Give it to the explorer toggle.
                var ours = dte.Commands.Item("{" + ExplorerPackage.CommandSetGuidString + "}", ExplorerPackage.ShowExplorerCommandId);
                ours.Bindings = new object[] { Gesture };

                var reveal = dte.Commands.Item("{" + ExplorerPackage.CommandSetGuidString + "}", ExplorerPackage.RevealCommandId);
                reveal.Bindings = new object[] { RevealGesture };
                return null;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }
    }
}
