using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Explorer.Core.Git;
using Explorer.Core.Indexing;
using Xunit;

namespace Explorer.Core.Tests
{
    public class GitTests
    {
        private static readonly string? GitPath = GitRunner.Locate();

        // ---- parsers on recorded output ----

        [Fact]
        public void Parses_status_header_and_every_entry_type()
        {
            var output = string.Join("\0", new[]
            {
                "# branch.oid 1a2b3c4d",
                "# branch.head feature/login",
                "# branch.upstream origin/feature/login",
                "# branch.ab +2 -1",
                "1 .M N... 100644 100644 100644 aaa bbb src/Api/Customer Controller.cs",
                "1 A. N... 000000 100644 100644 000 bbb src/New.cs",
                "1 .D N... 100644 100644 000000 aaa bbb src/Gone.cs",
                "2 R. N... 100644 100644 100644 aaa bbb R100 src/Renamed.cs", "src/Old.cs",
                "u UU N... 100644 100644 100644 100644 a b c src/Conflict.cs",
                "? docs/notes.md",
                "? build/",
                "",
            });
            var s = GitParsers.ParseStatus(output);

            Assert.Equal("feature/login", s.Branch);
            Assert.Equal("1a2b3c4d", s.HeadSha);
            Assert.Equal(2, s.Ahead);
            Assert.Equal(1, s.Behind);
            Assert.Equal(7, s.Files.Count);

            var byPath = s.Files.ToDictionary(f => f.RelativePath);
            Assert.Equal(GitChangeKind.Modified, byPath["src/Api/Customer Controller.cs"].Kind); // spaces in names are fine
            Assert.False(byPath["src/Api/Customer Controller.cs"].Staged);
            Assert.Equal(GitChangeKind.Added, byPath["src/New.cs"].Kind);
            Assert.True(byPath["src/New.cs"].Staged);
            Assert.Equal(GitChangeKind.Deleted, byPath["src/Gone.cs"].Kind);
            Assert.Equal(GitChangeKind.Renamed, byPath["src/Renamed.cs"].Kind);
            Assert.Equal("src/Old.cs", byPath["src/Renamed.cs"].OldPath);
            Assert.Equal(GitChangeKind.Conflicted, byPath["src/Conflict.cs"].Kind);
            Assert.Equal(GitChangeKind.Untracked, byPath["docs/notes.md"].Kind);
            Assert.True(byPath["build/"].IsUntrackedDirectory);
        }

        [Fact]
        public void Detached_head_and_initial_commit_are_handled()
        {
            var s = GitParsers.ParseStatus("# branch.oid (initial)\0# branch.head (detached)\0");
            Assert.True(s.Detached);
            Assert.Null(s.Branch);
            Assert.Null(s.HeadSha);
        }

        [Fact]
        public void Parses_name_status_including_renames()
        {
            var files = GitParsers.ParseNameStatus("M\0src/a.cs\0A\0src/b.cs\0D\0src/c.cs\0R087\0src/old.cs\0src/new.cs\0");
            Assert.Equal(4, files.Count);
            Assert.Equal(GitChangeKind.Modified, files[0].Kind);
            Assert.Equal(GitChangeKind.Added, files[1].Kind);
            Assert.Equal(GitChangeKind.Deleted, files[2].Kind);
            Assert.Equal(GitChangeKind.Renamed, files[3].Kind);
            Assert.Equal("src/new.cs", files[3].RelativePath);
            Assert.Equal("src/old.cs", files[3].OldPath);
        }

        // ---- real repositories ----

        private sealed class Repo : IDisposable
        {
            public string Root { get; }
            public GitRunner Git { get; }
            public Repo(string gitPath)
            {
                Root = Path.Combine(Path.GetTempPath(), "slnexp-git-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(Root);
                Git = new GitRunner(gitPath);
                Run("init", "-b", "main");
                Run("config", "user.email", "t@example.com");
                Run("config", "user.name", "Tester");
                Run("config", "commit.gpgsign", "false");
            }
            public void Run(params string[] args)
            {
                var r = Git.Run(Root, args);
                Assert.True(r.Ok, "git " + string.Join(" ", args) + " failed: " + r.Error);
            }
            public void Write(string rel, string content = "x")
            {
                var p = Path.Combine(Root, rel.Replace('/', '\\'));
                Directory.CreateDirectory(Path.GetDirectoryName(p)!);
                File.WriteAllText(p, content);
            }
            public void Commit(string message) { Run("add", "-A"); Run("commit", "-m", message); }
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

        private static GitService Service(Repo r, Func<string, string?>? over = null) =>
            new GitService(r.Git, new[] { Path.Combine(r.Root, "src") }, IndexBuilder.DefaultNoise, over, debounceMs: 150);

        [Fact]
        public void Status_gives_badges_for_files_folders_and_untracked_directories()
        {
            if (GitPath == null) return;
            using var repo = new Repo(GitPath);
            repo.Write("src/Api/a.cs"); repo.Write("src/Api/b.cs"); repo.Write("docs/readme.md");
            repo.Commit("first");

            repo.Write("src/Api/a.cs", "changed");
            repo.Write("src/Api/new.cs");
            repo.Write("newdir/x.cs");
            File.Delete(Path.Combine(repo.Root, "src", "Api", "b.cs"));

            using var svc = Service(repo);
            var r = svc.Repositories.Single();
            svc.Refresh(r);

            Assert.Equal("main", r.Branch);
            Assert.Equal("M", svc.BadgeFor(Path.Combine(repo.Root, "src", "Api", "a.cs"), false));
            Assert.Equal("D", svc.BadgeFor(Path.Combine(repo.Root, "src", "Api", "b.cs"), false));
            Assert.Equal("?", svc.BadgeFor(Path.Combine(repo.Root, "src", "Api", "new.cs"), false));
            Assert.Null(svc.BadgeFor(Path.Combine(repo.Root, "docs", "readme.md"), false));
            Assert.Equal("•", svc.BadgeFor(Path.Combine(repo.Root, "src", "Api"), true));      // folder containing changes
            Assert.Equal("•", svc.BadgeFor(Path.Combine(repo.Root, "src"), true));
            Assert.Null(svc.BadgeFor(Path.Combine(repo.Root, "docs"), true));
            Assert.Equal("?", svc.BadgeFor(Path.Combine(repo.Root, "newdir", "x.cs"), false)); // inside an untracked directory
        }

        [Fact]
        public void Repositories_are_discovered_per_project_folder()
        {
            if (GitPath == null) return;
            using var a = new Repo(GitPath);
            using var b = new Repo(GitPath);
            a.Write("src/one/x.cs"); b.Write("src/two/y.cs");
            var roots = GitService.FindRepositoryRoots(new[] { Path.Combine(a.Root, "src", "one"), Path.Combine(b.Root, "src", "two"), Path.Combine(a.Root, "src") });
            Assert.Equal(2, roots.Count);
            Assert.Contains(a.Root, roots);
            Assert.Contains(b.Root, roots);
            Assert.Empty(GitService.FindRepositoryRoots(new[] { Path.GetTempPath().TrimEnd('\\') + "\\no-such-folder-" + Guid.NewGuid().ToString("N") }));
        }

        [Fact]
        public void Changes_are_noticed_without_a_manual_refresh_and_noise_is_ignored()
        {
            if (GitPath == null) return;
            using var repo = new Repo(GitPath);
            repo.Write("src/a.cs"); repo.Commit("first");
            using var svc = Service(repo);
            var r = svc.Repositories.Single();
            svc.Start();
            WaitFor(() => r.State != null);

            var changed = 0;
            svc.Changed += () => Interlocked.Increment(ref changed);
            repo.Write("src/bin/ignored.dll");   // noise: must not cause a status run
            Thread.Sleep(600);
            Assert.Equal(0, Volatile.Read(ref changed));

            repo.Write("src/a.cs", "edited");
            WaitFor(() => svc.BadgeFor(Path.Combine(repo.Root, "src", "a.cs"), false) == "M");
        }

        [Fact]
        public void Base_branch_is_the_nearest_candidate_and_comparison_includes_committed_and_untracked_work()
        {
            if (GitPath == null) return;
            using var repo = new Repo(GitPath);
            repo.Write("src/a.cs"); repo.Commit("base");
            repo.Run("checkout", "-b", "develop");
            repo.Write("src/dev.cs"); repo.Commit("develop work");
            repo.Run("checkout", "-b", "feature/x");           // stems from develop, not main
            repo.Write("src/feature.cs"); repo.Commit("feature commit");
            repo.Write("src/a.cs", "edited after commit");     // uncommitted
            repo.Write("src/untracked.cs");

            using var svc = Service(repo);
            var r = svc.Repositories.Single();
            svc.Refresh(r);

            var (baseRef, mergeBase, error) = svc.ResolveBase(r);
            Assert.Null(error);
            Assert.Equal("develop", baseRef);                  // fewer commits since the merge base than main
            Assert.False(string.IsNullOrEmpty(mergeBase));

            var cmp = svc.CompareWithBase(r);
            var byPath = cmp.Files.ToDictionary(f => f.RelativePath);
            Assert.Equal(GitChangeKind.Added, byPath["src/feature.cs"].Kind);   // committed on the branch
            Assert.Equal(GitChangeKind.Modified, byPath["src/a.cs"].Kind);      // uncommitted edit
            Assert.Equal(GitChangeKind.Untracked, byPath["src/untracked.cs"].Kind);
            Assert.DoesNotContain("src/dev.cs", byPath.Keys);                   // belongs to develop, not this branch
        }

        [Fact]
        public void A_configured_base_branch_wins_and_a_missing_one_reports_an_error()
        {
            if (GitPath == null) return;
            using var repo = new Repo(GitPath);
            repo.Write("src/a.cs"); repo.Commit("base");
            repo.Run("checkout", "-b", "develop"); repo.Write("src/d.cs"); repo.Commit("d");
            repo.Run("checkout", "-b", "feature/x"); repo.Write("src/f.cs"); repo.Commit("f");

            using (var svc = Service(repo, _ => "main"))
            {
                var r = svc.Repositories.Single(); svc.Refresh(r);
                var cmp = svc.CompareWithBase(r);
                Assert.Equal("main", cmp.BaseRef);
                Assert.Contains(cmp.Files, f => f.RelativePath == "src/d.cs"); // develop's file counts as changed against main
            }
            using (var svc = Service(repo, _ => "nope"))
            {
                var r = svc.Repositories.Single(); svc.Refresh(r);
                var cmp = svc.CompareWithBase(r);
                Assert.Null(cmp.BaseRef);
                Assert.Contains("nope", cmp.Error);
            }
        }

        [Fact]
        public void A_file_can_be_extracted_as_it_was_at_the_base()
        {
            if (GitPath == null) return;
            using var repo = new Repo(GitPath);
            repo.Write("src/a.cs", "original"); repo.Commit("base");
            repo.Run("checkout", "-b", "feature/x");
            repo.Write("src/a.cs", "changed"); repo.Commit("edit");

            using var svc = Service(repo);
            var r = svc.Repositories.Single(); svc.Refresh(r);
            var temp = Path.Combine(Path.GetTempPath(), "slnexp-extract-" + Guid.NewGuid().ToString("N"));
            try
            {
                var path = svc.ExtractAtRevision(r, "main", "src/a.cs", temp);
                Assert.NotNull(path);
                Assert.Equal("original", File.ReadAllText(path!));
                Assert.Null(svc.ExtractAtRevision(r, "main", "src/does-not-exist.cs", temp));
            }
            finally { try { Directory.Delete(temp, true); } catch { } }
        }

        private static void WaitFor(Func<bool> cond, int ms = 8000)
        {
            var until = DateTime.UtcNow.AddMilliseconds(ms);
            while (!cond() && DateTime.UtcNow < until) Thread.Sleep(25);
            Assert.True(cond(), "condition not reached in time");
        }
    }
}
