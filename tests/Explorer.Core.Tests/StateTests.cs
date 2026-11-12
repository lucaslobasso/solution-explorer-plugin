using System;
using System.IO;
using System.Linq;
using System.Threading;
using Explorer.Core;
using Explorer.Core.ViewModels;
using Xunit;

namespace Explorer.Core.Tests
{
    public class StateTests
    {
        private static string TempFile() =>
            Path.Combine(Path.GetTempPath(), "slnexp-state-" + Guid.NewGuid().ToString("N"), "state.json");

        [Fact]
        public void View_position_and_pins_survive_a_restart()
        {
            var file = TempFile();
            try
            {
                using (var a = new StateStore(file))
                {
                    a.Remember("web", @"C:\sln\Web\Controllers\HomeController.cs");
                    a.TogglePin(@"C:\sln\Web\Controllers");
                }   // dispose saves

                using var b = new StateStore(file);
                Assert.Equal("web", b.ActiveView);
                Assert.Equal(@"C:\sln\Web\Controllers\HomeController.cs", b.SelectedIn("web"));
                Assert.Null(b.SelectedIn("docs"));
                Assert.True(b.IsPinned(@"c:\sln\web\controllers"));       // case-insensitive
            }
            finally { try { Directory.Delete(Path.GetDirectoryName(file)!, true); } catch { } }
        }

        [Fact]
        public void Toggling_a_pin_twice_unpins_and_announces_each_change()
        {
            using var s = new StateStore(TempFile());
            var changes = 0;
            s.PinsChanged += () => changes++;
            Assert.True(s.TogglePin(@"C:\a\b.cs"));
            Assert.False(s.TogglePin(@"C:\a\b.cs"));
            Assert.Empty(s.Pinned);
            Assert.Equal(2, changes);
        }

        [Fact]
        public void A_damaged_state_file_gives_a_clean_state()
        {
            var file = TempFile();
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            try
            {
                File.WriteAllText(file, "{ not json");
                using var s = new StateStore(file);
                Assert.Null(s.ActiveView);
                Assert.Empty(s.Pinned);
            }
            finally { try { Directory.Delete(Path.GetDirectoryName(file)!, true); } catch { } }
        }

        [Fact]
        public void Pins_saved_earlier_are_in_the_pinned_view_as_soon_as_the_session_opens()
        {
            using var t = new TempTree("Api/Api.csproj", "Api/Keep.cs");
            File.WriteAllText(Path.Combine(t.Root, "S.slnx"), "<Solution><Project Path=\"Api/Api.csproj\" /></Solution>");
            using (var earlier = new StateStore(Path.Combine(t.Root, ".vs", "S", "slnexplorer", "state.json")))
                earlier.TogglePin(Path.Combine(t.Root, "Api", "Keep.cs"));   // saved when disposed

            using var s = ExplorerSession.Open(Path.Combine(t.Root, "S.slnx"), SessionTests.NoUserConfig());
            var view = s.Views.Single(v => v.Id == "pinned");
            Assert.Equal(new[] { "Keep.cs" }, view.Columns[0].Items.Select(n => n.Name).ToArray());   // no refresh needed
        }

        [Fact]
        public void The_pinned_view_lists_pins_follows_changes_and_drops_missing_items()
        {
            using var t = new TempTree("Api/Api.csproj", "Api/Keep.cs", "Api/Folder/inner.cs", "Api/Gone.cs");
            File.WriteAllText(Path.Combine(t.Root, "S.slnx"), "<Solution><Project Path=\"Api/Api.csproj\" /></Solution>");
            using var s = ExplorerSession.Open(Path.Combine(t.Root, "S.slnx"), SessionTests.NoUserConfig());
            var view = s.Views.Single(v => v.Id == "pinned");
            Assert.Empty(view.Columns[0].Items);

            s.State.TogglePin(Path.Combine(t.Root, "Api", "Keep.cs"));
            s.State.TogglePin(Path.Combine(t.Root, "Api", "Folder"));
            s.State.TogglePin(Path.Combine(t.Root, "Api", "Gone.cs"));
            File.Delete(Path.Combine(t.Root, "Api", "Gone.cs"));
            view.Refresh();

            Assert.Equal(new[] { "Keep.cs", "Folder" }, view.Columns[0].Items.Select(n => n.Name).ToArray());   // pin order; the deleted one is skipped
            view.Select(0, 1);                                                                                   // a pinned folder can be drilled into
            Assert.Equal(new[] { "inner.cs" }, view.Columns[1].Items.Select(n => n.Name).ToArray());

            s.State.TogglePin(Path.Combine(t.Root, "Api", "Keep.cs"));                                           // unpin
            view.Refresh();
            Assert.Equal(new[] { "Folder" }, view.Columns[0].Items.Select(n => n.Name).ToArray());
        }
    }
}
