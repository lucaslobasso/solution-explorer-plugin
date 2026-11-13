using System.Collections.Generic;

namespace Explorer.Core.Model
{
    internal static class NodeListExtensions
    {
        /// <summary>Position of this exact node in the list, or -1. (IReadOnlyList has no IndexOf.)</summary>
        public static int IndexOfNode(this IReadOnlyList<ExplorerNode> list, ExplorerNode node)
        {
            for (var i = 0; i < list.Count; i++)
                if (ReferenceEquals(list[i], node)) return i;
            return -1;
        }
    }
}
