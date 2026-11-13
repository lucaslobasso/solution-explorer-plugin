using System;
using System.IO;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace Explorer.Vsix.Shell
{
    /// <summary>Opens Visual Studio's own side-by-side diff window for two files.</summary>
    internal static class DiffOpener
    {
        /// <summary>Folder for the "file as it was" copies. Old ones are cleaned up on start.</summary>
        public static string TempRoot => Path.Combine(Path.GetTempPath(), "SolutionExplorerPlus", "diff");

        public static void Open(string leftFile, string rightFile, string caption, string leftLabel, string rightLabel)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!(Package.GetGlobalService(typeof(SVsDifferenceService)) is IVsDifferenceService diff))
                throw new InvalidOperationException("Visual Studio's diff service is not available.");
            diff.OpenComparisonWindow2(leftFile, rightFile, caption, caption, leftLabel, rightLabel, "", "", 0);
        }

        /// <summary>A fresh empty file for the side of a diff where the file does not exist (added or deleted files).</summary>
        public static string EmptyFile(string like)
        {
            var dir = Path.Combine(TempRoot, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "(none)" + Path.GetExtension(like));
            File.WriteAllText(path, "");
            return path;
        }

        /// <summary>Remove diff copies older than a day; they are only needed while the diff window is open.</summary>
        public static void CleanOld()
        {
            try
            {
                if (!Directory.Exists(TempRoot)) return;
                foreach (var d in Directory.GetDirectories(TempRoot))
                    if (Directory.GetCreationTimeUtc(d) < DateTime.UtcNow.AddDays(-1)) Directory.Delete(d, true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
