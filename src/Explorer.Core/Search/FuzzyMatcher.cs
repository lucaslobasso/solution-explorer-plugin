using System;

namespace Explorer.Core.Search
{
    /// <summary>
    /// Case-insensitive fuzzy matcher (PLAN.md 4.3). Returns -1 for no match, otherwise a score where
    /// higher is better. A contiguous substring beats a scattered subsequence; word starts and
    /// consecutive characters earn bonuses. Allocation-free.
    /// </summary>
    public static class FuzzyMatcher
    {
        public const int NoMatch = -1;

        public static int Score(string query, string text)
        {
            if (query.Length == 0) return 0;
            if (text.Length < query.Length) return NoMatch;

            var idx = text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                // Contiguous: rank exact name > prefix > word-start > anywhere, shorter text first.
                var score = 1000 + query.Length * 10;
                if (text.Length == query.Length) score += 500;
                if (idx == 0) score += 300;
                else if (IsBoundary(text, idx)) score += 150;
                return score - idx - (text.Length - query.Length);
            }
            return SubsequenceScore(query, text);
        }

        private static int SubsequenceScore(string query, string text)
        {
            var score = 0;
            var qi = 0;
            var prev = -2;
            for (var ti = 0; ti < text.Length && qi < query.Length; ti++)
            {
                if (char.ToLowerInvariant(text[ti]) != char.ToLowerInvariant(query[qi])) continue;
                score += 10;
                if (ti == prev + 1) score += 15;       // consecutive
                if (IsBoundary(text, ti)) score += 25; // word start / camel hump
                if (qi == 0 && ti == 0) score += 20;
                prev = ti;
                qi++;
            }
            if (qi < query.Length) return NoMatch;
            return Math.Max(1, score - text.Length / 4);
        }

        private static bool IsBoundary(string text, int i)
        {
            if (i == 0) return true;
            var p = text[i - 1];
            if (p == '/' || p == '\\' || p == '.' || p == '_' || p == '-' || p == ' ') return true;
            return char.IsUpper(text[i]) && !char.IsUpper(p);
        }
    }
}
