using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Explorer.Core.Config;

namespace Explorer.Core.Rules
{
    public readonly struct RoleMatch
    {
        public RoleMatch(string roleId, string name, int nameStart, int nameLength, bool inFileName)
        {
            RoleId = roleId; Name = name; NameStart = nameStart; NameLength = nameLength; InFileName = inFileName;
        }
        public string RoleId { get; }
        /// <summary>The captured custom part, e.g. "Customer" for ICustomerService.cs.</summary>
        public string Name { get; }
        /// <summary>Where the custom part starts: inside the file name when <see cref="InFileName"/>, otherwise inside the whole path.</summary>
        public int NameStart { get; }
        public int NameLength { get; }
        /// <summary>False when the custom part is a folder name, as in Views/{name}/*.</summary>
        public bool InFileName { get; }
    }

    /// <summary>
    /// Turns the "nameRules" config into matching (PLAN.md 2.4). One engine for linked selection, smart rename
    /// preselection, linked-rename proposals and new-file shapes. The role with the most literal text wins, so
    /// ICustomerService.cs is "serviceInterface", not "service".
    /// </summary>
    public sealed class NameRuleSet
    {
        private sealed class Compiled
        {
            public string Id = "";
            public string Pattern = "";
            public Regex Regex = null!;
            public bool OnFileName;       // pattern has no slash: match the file name only
            public string? Scope;
            public int Literal;           // literal characters in the pattern: used to rank matches
            public string? NewFile;
        }

        private readonly List<Compiled> _roles = new List<Compiled>();
        private readonly Dictionary<string, HashSet<string>> _groups = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

        public NameRuleSet(NameRulesConfig? config)
        {
            foreach (var r in config?.Roles ?? new List<RoleConfig>())
            {
                if (r.Disabled || string.IsNullOrWhiteSpace(r.Pattern) || !r.Pattern.Contains("{name}")) continue;
                _roles.Add(Compile(r));
            }
            foreach (var g in config?.Links ?? new List<LinkGroupConfig>())
            {
                if (g.Disabled) continue;
                _groups[g.Id] = new HashSet<string>(g.Roles, StringComparer.OrdinalIgnoreCase);
            }
        }

        public IEnumerable<string> RoleIds => _roles.Select(r => r.Id);

        public bool HasGroup(string group) => _groups.ContainsKey(group);

        /// <summary>The first link group that contains this role, or null.</summary>
        public string? GroupContaining(string roleId) =>
            _groups.FirstOrDefault(g => g.Value.Contains(roleId)).Key;

        public bool IsRoleInGroup(string group, string roleId) =>
            _groups.TryGetValue(group, out var set) && set.Contains(roleId);

        public string? NewFileShape(string roleId) => _roles.FirstOrDefault(r => r.Id.Equals(roleId, StringComparison.OrdinalIgnoreCase))?.NewFile;

        /// <summary>Match a project-relative path (forward or back slashes). Null when no role applies.</summary>
        public RoleMatch? Match(string relativePath)
        {
            var path = relativePath.Replace('\\', '/');
            var slash = path.LastIndexOf('/');
            var fileName = slash < 0 ? path : path.Substring(slash + 1);

            Compiled? best = null;
            Match? bestMatch = null;
            foreach (var r in _roles)
            {
                if (r.Scope != null && !GlobMatcher.IsMatch(r.Scope, path)) continue;
                var m = r.Regex.Match(r.OnFileName ? fileName : path);
                if (!m.Success) continue;
                if (best == null || r.Literal > best.Literal) { best = r; bestMatch = m; }
            }
            if (best == null || bestMatch == null) return null;

            var g = bestMatch.Groups["name"];
            if (best.OnFileName) return new RoleMatch(best.Id, g.Value, g.Index, g.Length, true);
            var fileNameStart = slash + 1;
            return g.Index >= fileNameStart
                ? new RoleMatch(best.Id, g.Value, g.Index - fileNameStart, g.Length, true)
                : new RoleMatch(best.Id, g.Value, g.Index, g.Length, false);
        }

        /// <summary>Do two paths belong to the same feature (same captured name, roles linked by the group)?</summary>
        public bool AreLinked(string group, string pathA, string pathB)
        {
            var a = Match(pathA);
            var b = Match(pathB);
            if (a == null || b == null) return false;
            return IsRoleInGroup(group, a.Value.RoleId) && IsRoleInGroup(group, b.Value.RoleId)
                   && string.Equals(a.Value.Name, b.Value.Name, StringComparison.OrdinalIgnoreCase);
        }

        private static Compiled Compile(RoleConfig role)
        {
            var pattern = role.Pattern.Replace('\\', '/');
            var onFileName = pattern.IndexOf('/') < 0;
            var sb = new StringBuilder();
            sb.Append(onFileName ? "^" : "(?:^|/)");
            var literal = 0;
            for (var i = 0; i < pattern.Length; i++)
            {
                if (string.CompareOrdinal(pattern, i, "{name}", 0, 6) == 0)
                {
                    // After an uppercase prefix such as the "I" in I{name}Service, the name must itself start
                    // uppercase, otherwise IndexService.cs would be read as an interface called "ndex".
                    var afterUpperPrefix = i > 0 && char.IsUpper(pattern[i - 1]);
                    sb.Append(afterUpperPrefix ? "(?<name>(?-i:[A-Z])[^/]*?)" : "(?<name>[^/]+?)");
                    i += 5;
                    continue;
                }
                var c = pattern[i];
                if (c == '*') sb.Append("[^/]*");
                else { sb.Append(Regex.Escape(c.ToString())); literal++; }
            }
            // "Views/{name}/*" must match the folder part anywhere before the file name, so allow a trailing path.
            if (!onFileName && pattern.EndsWith("/*")) { sb.Length -= "[^/]*".Length; sb.Append(".*"); }
            sb.Append('$');
            return new Compiled
            {
                Id = role.Id,
                Pattern = pattern,
                OnFileName = onFileName,
                Scope = role.Scope,
                Literal = literal,
                NewFile = role.NewFile,
                Regex = new Regex(sb.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            };
        }
    }
}
