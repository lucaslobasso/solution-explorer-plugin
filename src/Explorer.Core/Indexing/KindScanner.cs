using System;
using System.Collections.Generic;

namespace Explorer.Core.Indexing
{
    /// <summary>What a C# file mainly declares, for the "interface / enum / class" search pills.</summary>
    public enum CodeKind : byte
    {
        Unknown = 0,   // not scanned yet (or not a C# file)
        None = 1,      // scanned: no top-level type (top-level statements, global usings, ...)
        Class = 2,
        Interface = 3,
        Enum = 4,
        Struct = 5,
        Record = 6,
        Delegate = 7,
    }

    /// <summary>
    /// A small hand-written scanner (PLAN.md 4.2): skips comments, strings, attributes and preprocessor lines and returns
    /// the kind of the first top-level type. No syntax tree and no compiler, so it costs a few KB of reads per file.
    /// </summary>
    public static class KindScanner
    {
        /// <summary>The most of a file that is read; a type declaration is always near the top.</summary>
        public const int MaxChars = 32 * 1024;

        public static CodeKind Scan(string text)
        {
            var n = Math.Min(text.Length, MaxChars);
            var braces = new Stack<bool>();       // one entry per open '{': true when it belongs to a namespace
            var typeDepth = 0;                    // open braces that are not namespaces
            var namespacePending = false;
            var i = 0;

            while (i < n)
            {
                var c = text[i];

                if (char.IsWhiteSpace(c)) { i++; continue; }

                // Comments.
                if (c == '/' && i + 1 < n && text[i + 1] == '/') { i = SkipLine(text, i, n); continue; }
                if (c == '/' && i + 1 < n && text[i + 1] == '*')
                {
                    var end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    i = end < 0 || end + 2 > n ? n : end + 2;
                    continue;
                }

                // Preprocessor lines (#if, #region, #nullable ...) when # starts the line.
                if (c == '#' && AtLineStart(text, i)) { i = SkipLine(text, i, n); continue; }

                // Strings and characters.
                if (c == '"' || ((c == '@' || c == '$') && StartsString(text, i, n))) { i = SkipString(text, i, n); continue; }
                if (c == '\'') { i = SkipChar(text, i, n); continue; }

                // Attributes at the top level: [Serializable], [assembly: Foo(...)]
                if (c == '[' && typeDepth == 0) { i = SkipBrackets(text, i, n); continue; }

                if (c == '{') { braces.Push(namespacePending); if (!namespacePending) typeDepth++; namespacePending = false; i++; continue; }
                if (c == '}') { if (braces.Count > 0 && !braces.Pop()) typeDepth--; i++; continue; }
                if (c == ';') { namespacePending = false; i++; continue; }

                if (char.IsLetter(c) || c == '_')
                {
                    var start = i;
                    while (i < n && (char.IsLetterOrDigit(text[i]) || text[i] == '_')) i++;
                    if (typeDepth != 0) continue; // only top-level declarations count

                    var len = i - start;
                    if (len == 9 && string.CompareOrdinal(text, start, "namespace", 0, 9) == 0) { namespacePending = true; continue; }
                    if (len == 5 && string.CompareOrdinal(text, start, "class", 0, 5) == 0) return CodeKind.Class;
                    if (len == 9 && string.CompareOrdinal(text, start, "interface", 0, 9) == 0) return CodeKind.Interface;
                    if (len == 4 && string.CompareOrdinal(text, start, "enum", 0, 4) == 0) return CodeKind.Enum;
                    if (len == 6 && string.CompareOrdinal(text, start, "struct", 0, 6) == 0) return CodeKind.Struct;
                    if (len == 8 && string.CompareOrdinal(text, start, "delegate", 0, 8) == 0) return CodeKind.Delegate;
                    if (len == 6 && string.CompareOrdinal(text, start, "record", 0, 6) == 0 && FollowedByTypeName(text, i, n)) return CodeKind.Record;
                    continue;
                }

                i++;
            }
            return CodeKind.None;
        }

        // "record" is only a keyword when a type name (or class/struct) follows; otherwise it is an ordinary identifier.
        private static bool FollowedByTypeName(string text, int i, int n)
        {
            while (i < n && char.IsWhiteSpace(text[i])) i++;
            return i < n && (char.IsLetter(text[i]) || text[i] == '_');
        }

        private static bool AtLineStart(string text, int i)
        {
            for (var k = i - 1; k >= 0; k--)
            {
                if (text[k] == '\n') return true;
                if (!char.IsWhiteSpace(text[k])) return false;
            }
            return true;
        }

        private static int SkipLine(string text, int i, int n)
        {
            while (i < n && text[i] != '\n') i++;
            return i;
        }

        private static bool StartsString(string text, int i, int n)
        {
            // @"..." $"..." $@"..." @$"..."
            var k = i;
            while (k < n && (text[k] == '@' || text[k] == '$')) k++;
            return k < n && text[k] == '"';
        }

        private static int SkipString(string text, int i, int n)
        {
            var verbatim = false;
            while (i < n && (text[i] == '@' || text[i] == '$')) { if (text[i] == '@') verbatim = true; i++; }
            if (i >= n || text[i] != '"') return i;

            // Raw string literal: """ ... """
            if (i + 2 < n && text[i + 1] == '"' && text[i + 2] == '"')
            {
                var end = text.IndexOf("\"\"\"", i + 3, StringComparison.Ordinal);
                return end < 0 ? n : end + 3;
            }

            i++;
            while (i < n)
            {
                var c = text[i];
                if (verbatim)
                {
                    if (c == '"') { if (i + 1 < n && text[i + 1] == '"') { i += 2; continue; } return i + 1; }
                }
                else
                {
                    if (c == '\\') { i += 2; continue; }
                    if (c == '"') return i + 1;
                    if (c == '\n') return i + 1; // an unterminated string ends at the line end
                }
                i++;
            }
            return n;
        }

        private static int SkipChar(string text, int i, int n)
        {
            i++;
            while (i < n)
            {
                if (text[i] == '\\') { i += 2; continue; }
                if (text[i] == '\'') return i + 1;
                if (text[i] == '\n') return i;
                i++;
            }
            return n;
        }

        private static int SkipBrackets(string text, int i, int n)
        {
            var depth = 0;
            while (i < n)
            {
                var c = text[i];
                if (c == '"' || ((c == '@' || c == '$') && StartsString(text, i, n))) { i = SkipString(text, i, n); continue; }
                if (c == '\'') { i = SkipChar(text, i, n); continue; }
                if (c == '[') depth++;
                else if (c == ']') { depth--; if (depth == 0) return i + 1; }
                i++;
            }
            return n;
        }
    }
}
