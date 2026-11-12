using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Explorer.Core;
using Explorer.Core.Indexing;
using Xunit;

namespace Explorer.Core.Tests
{
    public class SessionTests
    {
        private static void WaitFor(Func<bool> cond, int ms = 8000)
        {
            var until = DateTime.UtcNow.AddMilliseconds(ms);
            while (!cond() && DateTime.UtcNow < until) Thread.Sleep(25);
            Assert.True(cond(), "condition not reached in time");
        }

        /// <summary>Tests must never read the real %APPDATA% config.</summary>
        internal static string NoUserConfig() => Path.Combine(Path.GetTempPath(), "slnexp-none-" + Guid.NewGuid().ToString("N"), "config.json");

        private static string MakeSolution(TempTree t)
        {
            var path = Path.Combine(t.Root, "S.slnx");
            File.WriteAllText(path, "<Solution><Project Path=\"Api/Api.csproj\" /></Solution>");
            return path;
        }

        [Fact]
        public void Session_builds_index_in_background_and_searches()
        {
            using var t = new TempTree("Api/Api.csproj", "Api/CustomerService.cs");
            using var s = ExplorerSession.Open(MakeSolution(t), NoUserConfig());
            WaitFor(() => s.IndexReady);
            var hits = s.Search("custsvc", 10, CancellationToken.None);
            Assert.Single(hits);
            Assert.Equal("CustomerService.cs", s.Index.FileName(hits[0].File));
        }

        [Fact]
        public void Creating_a_file_updates_the_index_without_manual_refresh()
        {
            using var t = new TempTree("Api/Api.csproj");
            using var s = ExplorerSession.Open(MakeSolution(t), NoUserConfig());
            WaitFor(() => s.IndexReady);
            Assert.Empty(s.Search("brandnew", 10, CancellationToken.None));

            var changed = 0;
            s.FilesChanged += () => Interlocked.Increment(ref changed);
            File.WriteAllText(Path.Combine(t.Root, "Api", "BrandNewThing.cs"), "x");

            WaitFor(() => Volatile.Read(ref changed) > 0 && s.Search("brandnew", 10, CancellationToken.None).Count == 1);
        }

        [Fact]
        public void Changes_inside_noise_folders_do_not_fire()
        {
            using var t = new TempTree("Api/Api.csproj", "Api/bin/keep.txt");
            var fired = 0;
            using var w = new IndexWatcher(new[] { t.Root }, IndexBuilder.DefaultNoise, () => Interlocked.Increment(ref fired), quietMs: 100);
            File.WriteAllText(Path.Combine(t.Root, "Api", "bin", "new.dll"), "x");
            Thread.Sleep(800);
            Assert.Equal(0, Volatile.Read(ref fired));

            File.WriteAllText(Path.Combine(t.Root, "Api", "real.cs"), "x");
            WaitFor(() => Volatile.Read(ref fired) > 0);
        }

        [Fact]
        public void Disposing_a_session_stops_events()
        {
            using var t = new TempTree("Api/Api.csproj");
            var s = ExplorerSession.Open(MakeSolution(t), NoUserConfig());
            WaitFor(() => s.IndexReady);
            var changed = 0;
            s.FilesChanged += () => Interlocked.Increment(ref changed);
            s.Dispose();
            File.WriteAllText(Path.Combine(t.Root, "Api", "after.cs"), "x");
            Thread.Sleep(800);
            Assert.Equal(0, Volatile.Read(ref changed));
        }
    }
}
