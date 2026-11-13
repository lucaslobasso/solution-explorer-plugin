using System;
using System.Collections.Generic;
using System.Linq;
using Explorer.Core.Config;
using Explorer.Core.Git;
using Explorer.Core.Model;
using Explorer.Core.Rules;

namespace Explorer.Core.ViewModels
{
    /// <summary>Builds the runtime view for a configured view definition.</summary>
    public static class ViewFactory
    {
        public static IExplorerView Create(ViewConfig view, SolutionModel solution, NameRuleSet rules, IEnumerable<string> defaultNoise,
            Func<GitService?>? git = null, Func<string, bool, string?>? badge = null,
            Func<IReadOnlyList<ExplorerNode>>? pinnedRoots = null)
        {
            var columns = view.Columns ?? new List<ColumnConfig>();
            var hasDrill = columns.Any(c => string.Equals(c.Type, "drill", StringComparison.OrdinalIgnoreCase));
            var title = view.Title ?? view.Id;

            if (string.Equals(view.Type, "changes", StringComparison.OrdinalIgnoreCase))
            {
                var mode = string.Equals(view.Mode, "branch", StringComparison.OrdinalIgnoreCase) ? ChangesMode.Branch : ChangesMode.Uncommitted;
                return new ChangesViewModel(view.Id, title, mode, git ?? (() => null));
            }

            if (string.Equals(view.Type, "pinned", StringComparison.OrdinalIgnoreCase))
                return new ColumnsViewModel(new List<ExplorerNode>(), solution.Projects, view.Id, title, badge, pinnedRoots ?? (() => new List<ExplorerNode>()));

            if (columns.Count > 0 && !hasDrill)
                return new SideBySideViewModel(view, solution, rules, defaultNoise, badge);

            // No columns but a binding ("show only the Docs project"): start the drill-down at that part of the solution.
            if (columns.Count == 0 && view.Bind != null)
            {
                var roots = BoundRoots(view.Bind, solution);
                if (roots.Count > 0) return new ColumnsViewModel(roots, solution.Projects, view.Id, title, badge);
            }
            return new ColumnsViewModel(solution.Roots, solution.Projects, view.Id, title, badge);
        }

        private static List<ExplorerNode> BoundRoots(BindConfig bind, SolutionModel solution)
        {
            if (!string.IsNullOrEmpty(bind.Project))
                return solution.Projects.Where(p => GlobMatcher.IsMatch(bind.Project!, p.Name)).ToList();
            if (!string.IsNullOrEmpty(bind.SolutionFolder))
            {
                var folder = FindFolder(solution.Roots, bind.SolutionFolder!);
                if (folder != null) return folder.GetChildren().ToList();
            }
            return new List<ExplorerNode>();
        }

        private static ExplorerNode? FindFolder(IEnumerable<ExplorerNode> nodes, string name)
        {
            foreach (var n in nodes)
            {
                if (n.Kind != NodeKind.SolutionFolder) continue;
                if (string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase)) return n;
                var inner = FindFolder(n.GetChildren(), name);
                if (inner != null) return inner;
            }
            return null;
        }
    }
}
