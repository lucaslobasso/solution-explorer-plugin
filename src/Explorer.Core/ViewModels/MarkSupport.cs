using System.Collections.Generic;
using System.Linq;
using Explorer.Core.Model;

namespace Explorer.Core.ViewModels
{
    internal static class MarkSupport
    {
        /// <summary>The marked rows of a column, or just its current row when nothing is marked.</summary>
        public static IReadOnlyList<ExplorerNode> Targets(ColumnViewModel column)
        {
            var marked = column.Marked;
            if (marked.Count > 0) return marked;
            var current = column.Selected;
            return current == null ? new List<ExplorerNode>() : new List<ExplorerNode> { current };
        }
    }
}
