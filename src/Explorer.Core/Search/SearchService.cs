using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Explorer.Core.Indexing;

namespace Explorer.Core.Search
{
    public readonly struct SearchHit
    {
        public SearchHit(int file, int score) { File = file; Score = score; }
        public int File { get; }
        public int Score { get; }
    }

    /// <summary>
    /// The pills next to the search box: extensions (.cs, .cshtml) and kinds (interface, enum, class). Extensions combine
    /// with OR, kinds combine with OR, and the two groups combine with AND. Empty means no restriction.
    /// </summary>
    public sealed class SearchFilter
    {
        public static readonly SearchFilter None = new SearchFilter(null, null);

        public SearchFilter(IEnumerable<string>? extensions, IEnumerable<CodeKind>? kinds)
        {
            Extensions = extensions == null ? null : new HashSet<string>(extensions, StringComparer.OrdinalIgnoreCase);
            Kinds = kinds == null ? null : new HashSet<CodeKind>(kinds);
            if (Extensions != null && Extensions.Count == 0) Extensions = null;
            if (Kinds != null && Kinds.Count == 0) Kinds = null;
        }

        public HashSet<string>? Extensions { get; }
        public HashSet<CodeKind>? Kinds { get; }
        public bool IsEmpty => Extensions == null && Kinds == null;

        public bool Accepts(FileIndex index, int file)
        {
            if (Extensions != null && !Extensions.Contains(index.ExtensionOf(file))) return false;
            if (Kinds != null && !Kinds.Contains(index.KindOf(file))) return false;
            return true;
        }
    }

    /// <summary>
    /// In-memory file search over a <see cref="FileIndex"/> (PLAN.md 4.3). Matches the file name first; a query with a
    /// slash matches the relative path. Keeps only the top <c>limit</c> hits. Never touches disk.
    /// </summary>
    public sealed class SearchService
    {
        private const int PathPenalty = 400;

        public IReadOnlyList<SearchHit> Search(FileIndex index, string query, int limit = 200, CancellationToken ct = default, SearchFilter? filter = null)
        {
            query = query.Trim();
            filter = filter ?? SearchFilter.None;
            var hits = new List<SearchHit>(Math.Min(limit, 256));

            if (query.Length == 0)
            {
                // Pills alone list the matching files in folder order; with no pills there is nothing to show.
                if (filter.IsEmpty) return hits;
                for (var f = 0; f < index.FileCount && hits.Count < limit; f++)
                {
                    if ((f & 0x3FFF) == 0) ct.ThrowIfCancellationRequested();
                    if (filter.Accepts(index, f)) hits.Add(new SearchHit(f, 1));
                }
                return hits;
            }

            var worstScore = int.MinValue;
            var worstAt = -1;
            // Building a relative path allocates, so only match on paths when the query looks like one.
            var pathQuery = query.IndexOf('/') >= 0 || query.IndexOf('\\') >= 0;
            if (pathQuery) query = query.Replace('\\', '/');

            for (var f = 0; f < index.FileCount; f++)
            {
                if ((f & 0x3FFF) == 0) ct.ThrowIfCancellationRequested();
                if (!filter.IsEmpty && !filter.Accepts(index, f)) continue;

                var score = pathQuery ? FuzzyMatcher.NoMatch : FuzzyMatcher.Score(query, index.FileName(f));
                if (score < 0)
                {
                    if (!pathQuery) continue;
                    var pathScore = FuzzyMatcher.Score(query, index.RelativePath(f));
                    if (pathScore < 0) continue;
                    score = Math.Max(1, pathScore - PathPenalty);
                }

                if (hits.Count < limit)
                {
                    hits.Add(new SearchHit(f, score));
                    if (hits.Count == limit) RecomputeWorst(hits, out worstScore, out worstAt);
                }
                else if (score > worstScore)
                {
                    hits[worstAt] = new SearchHit(f, score);
                    RecomputeWorst(hits, out worstScore, out worstAt);
                }
            }

            hits.Sort((a, b) => b.Score != a.Score ? b.Score.CompareTo(a.Score) : a.File.CompareTo(b.File));
            return hits;
        }

        /// <summary>The most common extensions in the index (for the pill row), most frequent first.</summary>
        public static IReadOnlyList<KeyValuePair<string, int>> TopExtensions(FileIndex index, int take)
        {
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var f = 0; f < index.FileCount; f++)
            {
                var ext = index.ExtensionOf(f);
                if (ext.Length == 0) continue;
                counts.TryGetValue(ext, out var c);
                counts[ext] = c + 1;
            }
            return counts.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).Take(take).ToList();
        }

        private static void RecomputeWorst(List<SearchHit> hits, out int worstScore, out int worstAt)
        {
            worstScore = int.MaxValue;
            worstAt = 0;
            for (var i = 0; i < hits.Count; i++)
            {
                if (hits[i].Score < worstScore) { worstScore = hits[i].Score; worstAt = i; }
            }
        }
    }
}
