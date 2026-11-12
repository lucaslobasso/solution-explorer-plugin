using System;
using System.IO;
using System.Linq;
using Explorer.Core.Indexing;
using Explorer.Core.Search;
using Xunit;

namespace Explorer.Core.Tests
{
    public sealed class TempTree : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "slnexp-" + Guid.NewGuid().ToString("N"));

        public TempTree(params string[] relativeFiles)
        {
            foreach (var rel in relativeFiles)
            {
                var full = Path.Combine(Root, rel.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, "x");
            }
        }

        public void Dispose()
        {
            try { Directory.Delete(Root, true); } catch { }
        }
    }

    public class IndexAndSearchTests
    {
        [Fact]
        public void Builds_index_and_skips_noise_folders()
        {
            using var t = new TempTree("Api/Controllers/CustomerController.cs", "Api/bin/Debug/x.dll", "Api/obj/y.cs", "node_modules/z.js", "readme.md");
            var index = new IndexBuilder().Build(new[] { t.Root });
            var rel = Enumerable.Range(0, index.FileCount).Select(index.RelativePath).OrderBy(x => x).ToList();
            Assert.Equal(new[] { "Api/Controllers/CustomerController.cs", "readme.md" }, rel);
        }

        [Fact]
        public void Full_path_roundtrips()
        {
            using var t = new TempTree("a/b/c.txt");
            var index = new IndexBuilder().Build(new[] { t.Root });
            Assert.Single(Enumerable.Range(0, index.FileCount));
            Assert.Equal(Path.Combine(t.Root, "a", "b", "c.txt"), index.FilePath(0));
            Assert.True(File.Exists(index.FilePath(0)));
        }

        [Fact]
        public void Missing_root_is_ignored()
        {
            var index = new IndexBuilder().Build(new[] { Path.Combine(Path.GetTempPath(), "does-not-exist-" + Guid.NewGuid()) });
            Assert.Equal(0, index.FileCount);
        }

        [Theory]
        [InlineData("cust", "CustomerController.cs", true)]
        [InlineData("cc", "CustomerController.cs", true)]
        [InlineData("zzz", "CustomerController.cs", false)]
        [InlineData("CUSTOMER", "customercontroller.cs", true)]
        public void Fuzzy_matches(string query, string text, bool expected)
        {
            Assert.Equal(expected, FuzzyMatcher.Score(query, text) >= 0);
        }

        [Fact]
        public void Ranking_prefers_exact_then_prefix_then_scattered()
        {
            var exact = FuzzyMatcher.Score("customer", "customer");
            var prefix = FuzzyMatcher.Score("customer", "CustomerService.cs");
            var inside = FuzzyMatcher.Score("customer", "ICustomerService.cs");
            var scattered = FuzzyMatcher.Score("custsvc", "CustomerService.cs");
            Assert.True(exact > prefix, "exact > prefix");
            Assert.True(prefix > inside, "prefix > inside");
            Assert.True(inside > scattered, "contiguous > scattered");
            Assert.True(scattered > 0);
        }

        [Fact]
        public void Search_orders_best_first_and_respects_limit()
        {
            using var t = new TempTree("Customer.cs", "CustomerService.cs", "ICustomerService.cs", "Order.cs", "docs/customer-notes.md");
            var index = new IndexBuilder().Build(new[] { t.Root });
            var hits = new SearchService().Search(index, "customer", limit: 3);
            Assert.Equal(3, hits.Count);
            Assert.Equal("Customer.cs", index.FileName(hits[0].File));
            Assert.All(hits, h => Assert.Contains("ustomer", index.FileName(h.File), StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public void Search_can_match_on_path_when_name_does_not()
        {
            using var t = new TempTree("Views/Home/Index.cshtml", "Views/Orders/Index.cshtml");
            var index = new IndexBuilder().Build(new[] { t.Root });
            var hits = new SearchService().Search(index, "orders/index");
            Assert.Single(hits);
            Assert.Equal("Views/Orders/Index.cshtml", index.RelativePath(hits[0].File));
        }

        [Fact]
        public void Empty_query_returns_nothing()
        {
            using var t = new TempTree("a.cs");
            var index = new IndexBuilder().Build(new[] { t.Root });
            Assert.Empty(new SearchService().Search(index, "  "));
        }
    }
}
