using System;
using System.Collections.Generic;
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
    /// In-memory file search over a <see cref="FileIndex"/> (PLAN.md 4.3). Matches the file name first,
    /// then the relative path (with a penalty). Keeps only the top <c>limit</c> hits. Never touches disk.
    /// </summary>
    public sealed class SearchService
    {
        private const int PathPenalty = 400;

        public IReadOnlyList<SearchHit> Search(FileIndex index, string query, int limit = 200, CancellationToken ct = default)
        {
            query = query.Trim();
            var hits = new List<SearchHit>(Math.Min(limit, 256));
            if (query.Length == 0) return hits;

            var worstScore = int.MinValue;
            var worstAt = -1;
            // Building a relative path allocates, so only match on paths when the query looks like one.
            var pathQuery = query.IndexOf('/') >= 0 || query.IndexOf('\\') >= 0;
            if (pathQuery) query = query.Replace('\\', '/');

            for (var f = 0; f < index.FileCount; f++)
            {
                if ((f & 0x3FFF) == 0) ct.ThrowIfCancellationRequested();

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
