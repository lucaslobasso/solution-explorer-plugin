using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Explorer.Core;
using Explorer.Core.Git;
using Explorer.Core.Indexing;
using Explorer.Core.ViewModels;
using Xunit;

namespace Explorer.Core.Tests
{
    public class ChangesViewTests
    {
        private static readonly string? GitPath = GitRunner.Locate();

        /// <summary>A solution (one project, "Api") inside a real git repository on a feature branch off develop.</summary>
        private sealed class Fixture : IDisposable
        {
            public string Root { get; } = Path.Combine(Path.GetTempPath(), "slnexp-chg-" + Guid.NewGuid().ToString("N"));
            public GitRunner Git { get; }
            public string SolutionPath => Path.Combine(Root, "S.slnx");

            public Fixture(string gitPath)
            {
                Directory.CreateDirectory(Root);
                Git = new GitRunner(gitPath);
                Write("S.slnx", "<Solution><Project Path=\"Api/Api.csproj\" /></Solution>");
                Write("Api/Api.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />");
                Write("Api/Customer.cs", "original");
                Write("Api/Order.cs", "original");
                Run("init", "-b", "main"); Run("config", "user.email", "t@e.com"); Run("config", "user.name", "T"); Run("config", "commit.gpgsign", "false");
                Run("add", "-A"); Run("commit", "-m", "base");
                Run("checkout", "-b", "develop"); Write("Api/Dev.cs"); Run("add", "-A"); Run("commit", "-m", "dev");
                Run("checkout", "-b", "feature/x"); Write("Api/Feature.cs"); Run("add", "-A"); Run("commit", "-m", "feature");
                Write("Api/Customer.cs", "edited");           // uncommitted modification
                Write("Api/Brand New.cs");                     // untracked
                Write("Api/Generated/one.cs"); Write("Api/Generated/two.cs"); // untracked folder
                File.Delete(Path.Combine(Root, "Api", "Order.cs"));            // uncommitted delete
            }

            public void Run(params string[] args) { var r = Git.Run(Root, args); Assert.True(r.Ok, string.Join(" ", args) + ": " + r.Error); }
            public void Write(string rel, string content = "x")
            {
                var p = Path.Combine(Root, rel.Replace('/', '\\'));
                Directory.CreateDirectory(Path.GetDirectoryName(p)!);
                File.WriteAllText(p, content);
            }
            public void Dispose()
            {
                try
                {
                    foreach (var f in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
                    Directory.Delete(Root, true);
                }
                catch { }
            }
        }

        private static ExplorerSession Open(Fixture f) =>
            ExplorerSession.Open(f.SolutionPath, SessionTests.NoUserConfig());

        private static void WaitFor(Func<bool> cond, int ms = 10000)
        {
            var until = DateTime.UtcNow.AddMilliseconds(ms);
            while (!cond() && DateTime.UtcNow < until) Thread.Sleep(25);
            Assert.True(cond(), "condition not reached in time");
        }

        [Fact]
        public void Uncommitted_view_lists_each_changed_file_with_its_letter_and_expands_untracked_folders()
        {
            if (GitPath == null) return;
            using var f = new Fixture(GitPath);
            using var s = Open(f);
            WaitFor(() => s.Git != null && s.Git.Repositories.Count == 1 && s.Git.Repositories[0].State != null);

            var view = s.Views.Single(v => v.Id == "changes");
            view.Refresh();
            Assert.Equal(2, view.Columns.Count);
            Assert.Contains("feature/x", view.Columns[0].Items[0].Name);   // repository row shows the branch
            var rows = view.Columns[1].Items.ToDictionary(n => n.Name, n => n.Badge);
            Assert.Equal("M", rows["Api/Customer.cs"]);
            Assert.Equal("D", rows["Api/Order.cs"]);
            Assert.Equal("?", rows["Api/Brand New.cs"]);
            Assert.Equal("?", rows["Api/Generated/one.cs"]);               // files inside an untracked folder are listed
            Assert.Equal("?", rows["Api/Generated/two.cs"]);
            Assert.DoesNotContain("Api/Feature.cs", rows.Keys);            // committed, so not an uncommitted change
        }

        [Fact]
        public void Branch_view_shows_everything_since_the_nearest_base()
        {
            if (GitPath == null) return;
            using var f = new Fixture(GitPath);
            using var s = Open(f);
            WaitFor(() => s.Git != null && s.Git.Repositories.Count == 1 && s.Git.Repositories[0].State != null);

            var view = s.Views.Single(v => v.Id == "branch");
            view.Refresh();
            Assert.Contains("since develop", view.Columns[1].Title);       // develop is nearer than main
            var rows = view.Columns[1].Items.ToDictionary(n => n.Name, n => n.Badge);
            Assert.Equal("A", rows["Api/Feature.cs"]);                     // committed on the branch
            Assert.Equal("M", rows["Api/Customer.cs"]);                    // plus the uncommitted work
            Assert.Equal("?", rows["Api/Generated/one.cs"]);               // a new untracked folder's files belong to the branch's work too
            Assert.DoesNotContain("Api/Dev.cs", rows.Keys);                // belongs to develop
        }

        [Fact]
        public void Enter_opens_an_existing_file_and_every_row_knows_its_repo_and_revision()
        {
            if (GitPath == null) return;
            using var f = new Fixture(GitPath);
            using var s = Open(f);
            WaitFor(() => s.Git != null && s.Git.Repositories.Count == 1 && s.Git.Repositories[0].State != null);

            var view = s.Views.Single(v => v.Id == "branch");
            view.Refresh();
            string? opened = null;
            view.OpenFileRequested += p => opened = p;

            view.MoveRight();                                              // into the files column
            Assert.Equal(1, view.ActiveColumn);
            var idx = view.Columns[1].Items.ToList().FindIndex(n => n.Name == "Api/Customer.cs");
            view.Select(1, idx);
            var tag = (ChangeTag)view.CurrentNode!.Tag!;
            Assert.Equal(ChangesMode.Branch, tag.Mode);
            Assert.NotEqual("HEAD", tag.LeftRevision);                     // the common ancestor, not HEAD
            Assert.Equal(f.Root, tag.Repo.Root);

            view.Activate();
            Assert.Equal(Path.Combine(f.Root, "Api", "Customer.cs"), opened);

            opened = null;
            view.Select(1, view.Columns[1].Items.ToList().FindIndex(n => n.Name == "Api/Order.cs"));
            view.Activate();                                                // deleted: nothing to open
            Assert.Null(opened);
        }

        [Fact]
        public void Reveal_selects_the_repo_and_the_file()
        {
            if (GitPath == null) return;
            using var f = new Fixture(GitPath);
            using var s = Open(f);
            WaitFor(() => s.Git != null && s.Git.Repositories.Count == 1 && s.Git.Repositories[0].State != null);

            var view = s.Views.Single(v => v.Id == "changes");
            view.Refresh();
            Assert.True(view.Reveal(Path.Combine(f.Root, "Api", "Customer.cs")));
            Assert.Equal("Api/Customer.cs", view.CurrentNode!.Name);
            Assert.False(view.Reveal(Path.Combine(f.Root, "Api", "Dev.cs")));   // clean file: not in the list
        }

        [Fact]
        public void Tree_rows_carry_git_badges_and_folders_show_a_dot()
        {
            if (GitPath == null) return;
            using var f = new Fixture(GitPath);
            using var s = Open(f);
            WaitFor(() => s.Git != null && s.Git.Repositories.Count == 1 && s.Git.Repositories[0].State != null);

            var solution = s.Views.Single(v => v.Id == "solution");
            solution.Refresh();                                             // pick up the status that arrived after opening
            Assert.Equal("Api", solution.Columns[0].Items[0].Name);
            var files = solution.Columns[1].Items;
            Assert.Equal("M", files.Single(n => n.Name == "Customer.cs").Badge);
            Assert.Equal("?", files.Single(n => n.Name == "Generated").Badge);   // an entirely untracked folder is marked as untracked
            Assert.Equal("•", solution.Columns[0].Items[0].Badge);               // the Api project row: something inside changed
            Assert.Null(files.Single(n => n.Name == "Feature.cs").Badge);        // committed and clean
        }

        [Fact]
        public void Git_status_changes_reach_the_session_event_and_a_base_override_from_config_is_used()
        {
            if (GitPath == null) return;
            using var f = new Fixture(GitPath);
            File.WriteAllText(Path.Combine(f.Root, ".slnexplorer.json"), "{ \"repos\": { \"" + Path.GetFileName(f.Root) + "\": { \"baseBranch\": \"main\" } } }");
            using var s = Open(f);
            WaitFor(() => s.Git != null && s.Git.Repositories.Count == 1 && s.Git.Repositories[0].State != null);

            var cmp = s.Git!.CompareWithBase(s.Git.Repositories[0]);
            Assert.Equal("main", cmp.BaseRef);                              // the override beats the guess (develop)
            Assert.Contains(cmp.Files, x => x.RelativePath == "Api/Dev.cs");

            var gitEvents = 0;
            s.GitChanged += () => Interlocked.Increment(ref gitEvents);
            f.Write("Api/Customer.cs", "edited again");
            WaitFor(() => Volatile.Read(ref gitEvents) > 0);
        }

        [Fact]
        public void Without_a_repository_the_view_explains_itself()
        {
            using var t = new TempTree("Api/Api.csproj", "Api/a.cs");
            File.WriteAllText(Path.Combine(t.Root, "S.slnx"), "<Solution><Project Path=\"Api/Api.csproj\" /></Solution>");
            using var s = ExplorerSession.Open(Path.Combine(t.Root, "S.slnx"), SessionTests.NoUserConfig());
            var view = s.Views.Single(v => v.Id == "changes");
            Assert.Single(view.Columns[0].Items);
            Assert.Null(view.Columns[0].Items[0].FullPath);                 // an information row, not a repository
            Assert.False(string.IsNullOrEmpty(view.Columns[0].Items[0].Name));
        }
    }
}
