using System;
using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;

namespace Explorer.Core.Rules
{
    /// <summary>
    /// Small glob matcher over forward-slash paths: * (within a segment), ** (across segments), ? (one character).
    /// A pattern without a slash matches the file name only, so "*.cs" finds a .cs file at any depth.
    /// Case-insensitive. Compiled patterns are cached.
    /// </summary>
    public static class GlobMatcher
    {
        private static readonly ConcurrentDictionary<string, Regex> Cache = new ConcurrentDictionary<string, Regex>();

        public static bool IsMatch(string pattern, string path)
        {
            path = path.Replace('\\', '/');
            var matchName = pattern.IndexOf('/') < 0;
            var regex = Cache.GetOrAdd(pattern, Compile);
            if (matchName)
            {
                var slash = path.LastIndexOf('/');
                path = slash < 0 ? path : path.Substring(slash + 1);
            }
            return regex.IsMatch(path);
        }

        private static Regex Compile(string pattern)
        {
            var p = pattern.Replace('\\', '/');
            var sb = new StringBuilder("^");
            for (var i = 0; i < p.Length; i++)
            {
                var c = p[i];
                if (c == '*')
                {
                    if (i + 1 < p.Length && p[i + 1] == '*')
                    {
                        // "**/" matches zero or more whole segments; a trailing "**" matches everything.
                        if (i + 2 < p.Length && p[i + 2] == '/') { sb.Append("(?:.*/)?"); i += 2; }
                        else { sb.Append(".*"); i += 1; }
                    }
                    else sb.Append("[^/]*");
                }
                else if (c == '?') sb.Append("[^/]");
                else sb.Append(Regex.Escape(c.ToString()));
            }
            sb.Append('$');
            return new Regex(sb.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
        }
    }
}
