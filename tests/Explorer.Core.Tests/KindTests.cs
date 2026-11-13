using System;
using System.IO;
using System.Linq;
using System.Threading;
using Explorer.Core;
using Explorer.Core.Indexing;
using Explorer.Core.Search;
using Xunit;

namespace Explorer.Core.Tests
{
    public class KindTests
    {
        [Theory]
        [InlineData("namespace A;\r\n\r\npublic class Customer { }", CodeKind.Class)]
        [InlineData("namespace A\r\n{\r\n    public interface ICustomer { }\r\n}", CodeKind.Interface)]
        [InlineData("namespace A;\npublic enum Color { Red }", CodeKind.Enum)]
        [InlineData("namespace A;\npublic readonly struct Point { }", CodeKind.Struct)]
        [InlineData("namespace A;\npublic record Person(string Name);", CodeKind.Record)]
        [InlineData("namespace A;\npublic record struct Pair(int A, int B);", CodeKind.Record)]
        [InlineData("namespace A;\npublic delegate void Handler(object sender);", CodeKind.Delegate)]
        [InlineData("using System;\n\nConsole.WriteLine(\"hi\");", CodeKind.None)]
        [InlineData("", CodeKind.None)]
        public void Scans_the_first_top_level_type(string source, CodeKind expected)
        {
            Assert.Equal(expected, KindScanner.Scan(source));
        }

        [Fact]
        public void Comments_strings_attributes_and_preprocessor_lines_are_skipped()
        {
            var source = @"// public class NotThis { }
/* public interface AlsoNot { } */
#if DEBUG
#region stuff
#endregion
#endif
using System;
using Alias = System.Collections.Generic.List<string>;
[assembly: System.Reflection.AssemblyTitle(""class Fake { }"")]
namespace A
{
    /// <summary>public enum Doc { }</summary>
    [System.Serializable]
    [Obsolete(""interface IFake { }"")]
    public sealed class Real
    {
        private const string Text = ""public enum InsideString { }"";
        private const string Verbatim = @""
            public interface InsideVerbatim { }"";
        private string Interp = $""{1} class "";
        private char C = '""';
        public enum Nested { A }       // nested types do not count
        public interface INested { }
    }
}";
            Assert.Equal(CodeKind.Class, KindScanner.Scan(source));
        }

        [Fact]
        public void A_record_used_as_a_plain_word_is_not_a_declaration()
        {
            Assert.Equal(CodeKind.Interface, KindScanner.Scan("namespace A;\r\n// record\r\npublic interface IThing { }"));
        }

        [Fact]
        public void Raw_string_literals_are_skipped()
        {
            var source = "namespace A;\r\npublic static class K { public const string S = \"\"\"\r\n  class Fake\r\n  \"\"\"; }";
            Assert.Equal(CodeKind.Class, KindScanner.Scan(source));
        }

        [Fact]
        public void Only_the_top_of_a_huge_file_is_read()
        {
            var filler = new string(' ', KindScanner.MaxChars + 100);
            Assert.Equal(CodeKind.None, KindScanner.Scan(filler + "public class TooFarAway { }"));
        }

        // ---- cache ----

        [Fact]
        public void The_store_round_trips_and_ignores_stale_entries()
        {
            var file = Path.Combine(Path.GetTempPath(), "slnexp-kinds-" + Guid.NewGuid().ToString("N"), "k.bin");
            try
            {
                var store = new KindStore();
                store.Set(@"C:\a\A.cs", 100, 10, CodeKind.Interface);
                store.Save(file);

                var loaded = KindStore.Load(file);
                Assert.True(loaded.TryGet(@"c:\a\a.cs", 100, 10, out var kind));  // case-insensitive path
                Assert.Equal(CodeKind.Interface, kind);
                Assert.False(loaded.TryGet(@"C:\a\A.cs", 101, 10, out _));         // edited (time changed)
                Assert.False(loaded.TryGet(@"C:\a\A.cs", 100, 11, out _));         // edited (size changed)
            }
            finally { try { Directory.Delete(Path.GetDirectoryName(file)!, true); } catch { } }
        }

        [Fact]
        public void A_damaged_or_foreign_cache_file_is_ignored()
        {
            var dir = Path.Combine(Path.GetTempPath(), "slnexp-kinds-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var file = Path.Combine(dir, "k.bin");
                File.WriteAllBytes(file, new byte[] { 1, 2, 3 });
                Assert.Equal(0, KindStore.Load(file).Count);
                File.WriteAllBytes(file, new byte[0]);
                Assert.Equal(0, KindStore.Load(file).Count);
                Assert.Equal(0, KindStore.Load(Path.Combine(dir, "missing.bin")).Count);
            }
            finally { Directory.Delete(dir, true); }
        }

        // ---- pills over a real index ----

        private static TempTree Tree()
        {
            var t = new TempTree("Api/Api.csproj", "Api/Customer.cs", "Api/ICustomer.cs", "Api/Color.cs", "Api/Views/Index.cshtml", "Api/site.js");
            File.WriteAllText(Path.Combine(t.Root, "Api", "Customer.cs"), "namespace A; public class Customer { }");
            File.WriteAllText(Path.Combine(t.Root, "Api", "ICustomer.cs"), "namespace A; public interface ICustomer { }");
            File.WriteAllText(Path.Combine(t.Root, "Api", "Color.cs"), "namespace A; public enum Color { Red }");
            File.WriteAllText(Path.Combine(t.Root, "S.slnx"), "<Solution><Project Path=\"Api/Api.csproj\" /></Solution>");
            return t;
        }

        private static void WaitFor(Func<bool> cond, int ms = 8000)
        {
            var until = DateTime.UtcNow.AddMilliseconds(ms);
            while (!cond() && DateTime.UtcNow < until) Thread.Sleep(25);
            Assert.True(cond(), "condition not reached in time");
        }

        [Fact]
        public void Kinds_are_scanned_in_the_background_and_filter_the_search()
        {
            using var t = Tree();
            using var s = ExplorerSession.Open(Path.Combine(t.Root, "S.slnx"), SessionTests.NoUserConfig());
            WaitFor(() => s.IndexReady);
            WaitFor(() => s.Index.FileCount > 0 && Enumerable.Range(0, s.Index.FileCount)
                .Where(f => s.Index.FileName(f).EndsWith(".cs")).All(f => s.Index.KindOf(f) != CodeKind.Unknown));

            Func<string, SearchFilter, string[]> find = (q, f) =>
                s.Search(q, 50, CancellationToken.None, f).Select(h => s.Index.FileName(h.File)).OrderBy(x => x).ToArray();

            Assert.Equal(new[] { "ICustomer.cs" }, find("", new SearchFilter(null, new[] { CodeKind.Interface })));
            Assert.Equal(new[] { "Color.cs" }, find("", new SearchFilter(null, new[] { CodeKind.Enum })));
            Assert.Equal(new[] { "Customer.cs", "ICustomer.cs" }, find("custo", SearchFilter.None).Where(n => n.EndsWith(".cs")).ToArray());
            Assert.Equal(new[] { "ICustomer.cs" }, find("custo", new SearchFilter(null, new[] { CodeKind.Interface })));
            Assert.Equal(new[] { "Index.cshtml" }, find("", new SearchFilter(new[] { ".cshtml" }, null)));
            Assert.Equal(new[] { "Color.cs", "Customer.cs", "ICustomer.cs" }, find("", new SearchFilter(new[] { ".cs" }, null)));
            // extension AND kind
            Assert.Empty(find("", new SearchFilter(new[] { ".js" }, new[] { CodeKind.Class })));
            // kinds combine with OR
            Assert.Equal(new[] { "Color.cs", "ICustomer.cs" }, find("", new SearchFilter(null, new[] { CodeKind.Interface, CodeKind.Enum })));
        }

        [Fact]
        public void Kinds_survive_a_restart_through_the_cache_file()
        {
            using var t = Tree();
            var sln = Path.Combine(t.Root, "S.slnx");
            using (var first = ExplorerSession.Open(sln, SessionTests.NoUserConfig()))
            {
                WaitFor(() => first.IndexReady);
                WaitFor(() => File.Exists(Path.Combine(t.Root, ".vs", "S", "slnexplorer", "kinds.bin")));
            }
            using var second = ExplorerSession.Open(sln, SessionTests.NoUserConfig());
            WaitFor(() => second.IndexReady);
            // Straight from the cache: known immediately, no waiting for a scan.
            var iface = Enumerable.Range(0, second.Index.FileCount).First(f => second.Index.FileName(f) == "ICustomer.cs");
            Assert.Equal(CodeKind.Interface, second.Index.KindOf(iface));
        }

        [Fact]
        public void Top_extensions_are_counted()
        {
            using var t = Tree();
            var index = new IndexBuilder().Build(new[] { t.Root });
            var top = SearchService.TopExtensions(index, 3);
            Assert.Equal(".cs", top[0].Key);
            Assert.Equal(3, top[0].Value);
        }
    }
}
