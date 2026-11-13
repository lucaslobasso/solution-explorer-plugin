using System;
using System.IO;
using System.Linq;
using System.Threading;
using Explorer.Core;
using Explorer.Core.Config;
using Explorer.Core.Indexing;
using Explorer.Core.Model;
using Explorer.Core.Rules;
using Explorer.Core.ViewModels;
using Xunit;

namespace Explorer.Core.Tests
{
    public class ViewTests
    {
        private const string WebViewJson = @"{
  ""views"": [
    { ""id"": ""web"", ""title"": ""ERP web"", ""linked"": { ""group"": ""feature"", ""mode"": ""MODE"" },
      ""columns"": [
        { ""type"": ""list"", ""title"": ""Controllers"", ""bind"": { ""project"": ""Web"", ""path"": ""Controllers"", ""include"": [""*Controller.cs""] } },
        { ""type"": ""list"", ""title"": ""Views"",       ""bind"": { ""project"": ""Web"", ""path"": ""Views"" } },
        { ""type"": ""list"", ""title"": ""JS"",          ""bind"": { ""project"": ""Web"", ""path"": ""wwwroot"", ""include"": [""**/*.js""] } }
      ] },
    { ""id"": ""docs"", ""title"": ""Docs"", ""bind"": { ""project"": ""Docs"" } }
  ]
}";

        private static TempTree WebSolution(string mode)
        {
            var t = new TempTree(
                "Web/Web.csproj",
                "Web/Controllers/CustomerController.cs", "Web/Controllers/OrderController.cs",
                "Web/Views/Customer/Index.cshtml", "Web/Views/Customer/Edit.cshtml", "Web/Views/Order/Index.cshtml",
                "Web/wwwroot/js/Customer.js", "Web/wwwroot/js/Order.js", "Web/wwwroot/js/site.js",
                "Docs/Docs.csproj", "Docs/guide.md");
            File.WriteAllText(Path.Combine(t.Root, "S.slnx"),
                "<Solution><Project Path=\"Web/Web.csproj\" /><Project Path=\"Docs/Docs.csproj\" /></Solution>");
            File.WriteAllText(Path.Combine(t.Root, ConfigLoader.SharedFileName), WebViewJson.Replace("MODE", mode));
            return t;
        }

        private static ExplorerSession Open(TempTree t) =>
            ExplorerSession.Open(Path.Combine(t.Root, "S.slnx"), SessionTests.NoUserConfig());

        [Fact]
        public void Config_creates_the_configured_views_in_order()
        {
            using var t = WebSolution("highlight");
            using var s = Open(t);
            Assert.Equal(new[] { "solution", "changes", "branch", "pinned", "web", "docs" }, s.Views.Select(v => v.Id).ToArray());
            Assert.IsType<ColumnsViewModel>(s.Views[0]);
            Assert.IsType<ChangesViewModel>(s.Views[1]);
            Assert.IsType<ChangesViewModel>(s.Views[2]);
            Assert.IsType<ColumnsViewModel>(s.Views[3]);
            Assert.IsType<SideBySideViewModel>(s.Views[4]);
            Assert.IsType<ColumnsViewModel>(s.Views[5]);
        }

        [Fact]
        public void Side_by_side_columns_list_files_by_binding_and_globs()
        {
            using var t = WebSolution("highlight");
            using var s = Open(t);
            var web = s.Views.Single(v => v.Id == "web");
            Assert.Equal(3, web.Columns.Count);
            Assert.Equal(new[] { "CustomerController.cs", "OrderController.cs" }, web.Columns[0].Items.Select(i => i.Name).ToArray());
            Assert.Equal(new[] { "Customer/Edit.cshtml", "Customer/Index.cshtml", "Order/Index.cshtml" }, web.Columns[1].Items.Select(i => i.Name).ToArray());
            Assert.Equal(new[] { "js/Customer.js", "js/Order.js", "js/site.js" }, web.Columns[2].Items.Select(i => i.Name).ToArray());
        }

        [Fact]
        public void A_bound_view_with_no_columns_starts_at_that_project()
        {
            using var t = WebSolution("highlight");
            using var s = Open(t);
            var docs = s.Views.Single(v => v.Id == "docs");
            Assert.Equal(new[] { "Docs" }, docs.Columns[0].Items.Select(i => i.Name).ToArray());
            Assert.Equal(new[] { "Docs.csproj", "guide.md" }, docs.Columns[1].Items.Select(i => i.Name).ToArray());
        }

        [Fact]
        public void Linked_highlight_marks_related_rows_and_moves_the_other_selections()
        {
            using var t = WebSolution("highlight");
            using var s = Open(t);
            var web = s.Views.Single(v => v.Id == "web");

            web.Select(0, 0); // CustomerController.cs
            var views = web.Columns[1];
            var js = web.Columns[2];
            Assert.Equal(new[] { "Customer/Edit.cshtml", "Customer/Index.cshtml" }, views.Items.Where(i => i.IsLinked).Select(i => i.Name).ToArray());
            Assert.Equal(new[] { "js/Customer.js" }, js.Items.Where(i => i.IsLinked).Select(i => i.Name).ToArray());
            Assert.Equal("Customer/Edit.cshtml", views.Selected!.Name);
            Assert.Equal("js/Customer.js", js.Selected!.Name);

            web.Select(0, 1); // OrderController.cs
            Assert.Equal(new[] { "Order/Index.cshtml" }, views.Items.Where(i => i.IsLinked).Select(i => i.Name).ToArray());
            Assert.Equal(new[] { "js/Order.js" }, js.Items.Where(i => i.IsLinked).Select(i => i.Name).ToArray());
            Assert.Equal(3, views.Items.Count); // highlight mode keeps every row
        }

        [Fact]
        public void Linked_filter_narrows_the_other_columns()
        {
            using var t = WebSolution("filter");
            using var s = Open(t);
            var web = s.Views.Single(v => v.Id == "web");

            web.Select(0, 0); // CustomerController.cs
            Assert.Equal(new[] { "Customer/Edit.cshtml", "Customer/Index.cshtml" }, web.Columns[1].Items.Select(i => i.Name).ToArray());
            Assert.Equal(new[] { "js/Customer.js" }, web.Columns[2].Items.Select(i => i.Name).ToArray());

            web.Select(0, 1); // OrderController.cs
            Assert.Equal(new[] { "Order/Index.cshtml" }, web.Columns[1].Items.Select(i => i.Name).ToArray());
        }

        [Fact]
        public void Selecting_an_unrelated_file_clears_the_links()
        {
            using var t = WebSolution("highlight");
            using var s = Open(t);
            var web = s.Views.Single(v => v.Id == "web");
            web.Select(0, 0);
            Assert.Contains(web.Columns[1].Items, i => i.IsLinked);

            web.Select(2, 2); // site.js has no role
            Assert.DoesNotContain(web.Columns[1].Items, i => i.IsLinked);
            Assert.DoesNotContain(web.Columns[0].Items, i => i.IsLinked);
        }

        [Fact]
        public void The_column_you_select_in_shows_everything_while_the_others_narrow_to_it()
        {
            using var t = WebSolution("filter");
            using var s = Open(t);
            var web = s.Views.Single(v => v.Id == "web");
            web.Select(0, 0);
            Assert.Single(web.Columns[2].Items);          // only Customer.js

            web.Select(2, 0);                             // now Customer.js is the source
            Assert.Equal(3, web.Columns[2].Items.Count);  // its own column is not narrowed
            Assert.Equal(2, web.Columns[1].Items.Count);  // the views column is narrowed to Customer views
            Assert.Single(web.Columns[0].Items);          // and controllers to CustomerController

            web.SetFilter("zzz");                         // type-to-filter in the active column
            Assert.Empty(web.Columns[2].Items);
            web.SetFilter("");
            Assert.Equal(3, web.Columns[2].Items.Count);
        }

        [Fact]
        public void Left_and_right_hop_between_side_by_side_columns()
        {
            using var t = WebSolution("highlight");
            using var s = Open(t);
            var web = s.Views.Single(v => v.Id == "web");
            Assert.Equal(0, web.ActiveColumn);
            web.MoveRight(); Assert.Equal(1, web.ActiveColumn);
            web.MoveRight(); Assert.Equal(2, web.ActiveColumn);
            web.MoveRight(); Assert.Equal(2, web.ActiveColumn);
            web.MoveLeft(); Assert.Equal(1, web.ActiveColumn);
        }

        [Fact]
        public void Enter_opens_the_selected_file_in_a_side_by_side_view()
        {
            using var t = WebSolution("highlight");
            using var s = Open(t);
            var web = s.Views.Single(v => v.Id == "web");
            string? opened = null;
            web.OpenFileRequested += p => opened = p;
            web.Select(0, 1);
            web.Activate();
            Assert.EndsWith(Path.Combine("Controllers", "OrderController.cs"), opened);
        }

        [Fact]
        public void Type_to_filter_narrows_the_active_column_and_clears()
        {
            using var t = WebSolution("highlight");
            using var s = Open(t);
            var solution = s.Views[0];
            solution.SetFilter("docs");
            Assert.Equal(new[] { "Docs" }, solution.Columns[0].Items.Select(i => i.Name).ToArray());
            Assert.Equal("Docs", solution.CurrentNode!.Name);
            Assert.Equal(2, solution.Columns.Count); // the next column follows the single match

            solution.SetFilter("");
            Assert.Equal(2, solution.Columns[0].Items.Count);
        }

        [Fact]
        public void Reveal_selects_a_file_deep_in_the_drill_down_view()
        {
            using var t = WebSolution("highlight");
            using var s = Open(t);
            var view = s.Views[0];
            var target = Path.Combine(t.Root, "Web", "Views", "Customer", "Edit.cshtml");

            Assert.True(view.Reveal(target));
            Assert.Equal("Edit.cshtml", view.CurrentNode!.Name);
            Assert.Equal(target, view.CurrentNode.FullPath);
            Assert.Equal(view.Columns.Count - 1, view.ActiveColumn);

            Assert.False(view.Reveal(Path.Combine(t.Root, "Elsewhere", "x.cs")));
        }

        [Fact]
        public void Reveal_in_a_side_by_side_view_finds_the_column_holding_the_file()
        {
            using var t = WebSolution("highlight");
            using var s = Open(t);
            var web = s.Views.Single(v => v.Id == "web");
            Assert.True(web.Reveal(Path.Combine(t.Root, "Web", "wwwroot", "js", "Order.js")));
            Assert.Equal(2, web.ActiveColumn);
            Assert.Equal("js/Order.js", web.CurrentNode!.Name);
        }

        [Fact]
        public void Editing_the_shared_config_rebuilds_the_views()
        {
            using var t = WebSolution("highlight");
            using var s = Open(t);
            Assert.Contains("web", s.Views.Select(v => v.Id));

            var changed = 0;
            s.ConfigChanged += () => Interlocked.Increment(ref changed);
            File.WriteAllText(Path.Combine(t.Root, ConfigLoader.SharedFileName), @"{ ""views"": [ { ""id"": ""web"", ""disabled"": true } ] }");

            var until = DateTime.UtcNow.AddSeconds(8);
            while (Volatile.Read(ref changed) == 0 && DateTime.UtcNow < until) Thread.Sleep(25);
            Assert.True(Volatile.Read(ref changed) > 0, "config change was not noticed");
            Assert.DoesNotContain("web", s.Views.Select(v => v.Id));
        }

        [Fact]
        public void A_broken_config_keeps_the_session_working_and_reports_the_error()
        {
            using var t = WebSolution("highlight");
            using var s = Open(t);
            var changed = 0;
            s.ConfigChanged += () => Interlocked.Increment(ref changed);
            File.WriteAllText(Path.Combine(t.Root, ConfigLoader.SharedFileName), "{ not json");

            var until = DateTime.UtcNow.AddSeconds(8);
            while (Volatile.Read(ref changed) == 0 && DateTime.UtcNow < until) Thread.Sleep(25);
            Assert.True(Volatile.Read(ref changed) > 0);
            Assert.Single(s.Configuration.Errors);
            Assert.Contains("solution", s.Views.Select(v => v.Id)); // defaults still apply
        }
    }
}
