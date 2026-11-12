using System;
using System.IO;
using System.Linq;
using Explorer.Core;
using Xunit;

namespace Explorer.Core.Tests
{
    /// <summary>Guards for the architecture rules in PLAN.md section 3 and spec section 5.</summary>
    public class GuardTests
    {
        [Fact]
        public void Core_does_not_reference_Visual_Studio_or_WPF()
        {
            var refs = typeof(CoreInfo).Assembly.GetReferencedAssemblies().Select(a => a.Name ?? "").ToList();
            var banned = refs.Where(n =>
                n.StartsWith("Microsoft.VisualStudio", StringComparison.OrdinalIgnoreCase) ||
                n.StartsWith("PresentationFramework", StringComparison.OrdinalIgnoreCase) ||
                n.StartsWith("PresentationCore", StringComparison.OrdinalIgnoreCase) ||
                n.StartsWith("WindowsBase", StringComparison.OrdinalIgnoreCase)).ToList();
            Assert.Empty(banned);
        }

        [Fact]
        public void UI_sources_never_start_a_drag_or_allow_drop()
        {
            var root = FindRepoRoot();
            var sep = Path.DirectorySeparatorChar;
            var offenders = Directory.EnumerateFiles(Path.Combine(root, "src"), "*.*", SearchOption.AllDirectories)
                .Where(f => (f.EndsWith(".cs") || f.EndsWith(".xaml"))
                            && !f.Contains(sep + "obj" + sep)
                            && !f.Contains(sep + "bin" + sep))
                .Where(f =>
                {
                    var text = File.ReadAllText(f);
                    return text.Contains("DoDragDrop") || text.Contains("AllowDrop=\"True\"");
                }).ToList();
            Assert.Empty(offenders);
        }

        private static string FindRepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "SPEC.md"))) dir = dir.Parent;
            return dir?.FullName ?? throw new InvalidOperationException("Repo root (SPEC.md) not found.");
        }
    }
}
