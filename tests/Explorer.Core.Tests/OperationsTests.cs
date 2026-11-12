using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Explorer.Core.Config;
using Explorer.Core.Indexing;
using Explorer.Core.Model;
using Explorer.Core.Operations;
using Explorer.Core.Rules;
using Xunit;

namespace Explorer.Core.Tests
{
    public class OperationsTests
    {
        private static NameRuleSet Rules()
        {
            var errors = new List<string>();
            return new NameRuleSet(ConfigLoader.Parse(DefaultConfig.Json, "d", errors)!.NameRules);
        }

        private static (TempTree tree, ProjectInfo project) SdkProject(params string[] extraFiles)
        {
            var files = new List<string> { "Api/Api.csproj" };
            files.AddRange(extraFiles);
            var t = new TempTree(files.ToArray());
            File.WriteAllText(Path.Combine(t.Root, "Api", "Api.csproj"),
                "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><RootNamespace>Acme.Api</RootNamespace></PropertyGroup></Project>");
            return (t, ProjectInfo.Read(Path.Combine(t.Root, "Api", "Api.csproj")));
        }

        // ---- project info ----

        [Fact]
        public void Reads_sdk_style_and_root_namespace()
        {
            var (t, p) = SdkProject();
            using (t)
            {
                Assert.True(p.IsSdkStyle);
                Assert.Equal("Acme.Api", p.RootNamespace);
                Assert.True(p.IsCSharp);
            }
        }

        [Fact]
        public void Old_style_project_is_detected()
        {
            using var t = new TempTree("Old/Old.csproj");
            File.WriteAllText(Path.Combine(t.Root, "Old", "Old.csproj"),
                "<Project ToolsVersion=\"15.0\" xmlns=\"http://schemas.microsoft.com/developer/msbuild/2003\"><PropertyGroup><RootNamespace>Legacy.Old</RootNamespace></PropertyGroup></Project>");
            var p = ProjectInfo.Read(Path.Combine(t.Root, "Old", "Old.csproj"));
            Assert.False(p.IsSdkStyle);
            Assert.Equal("Legacy.Old", p.RootNamespace);
        }

        // ---- new file / folder ----

        [Fact]
        public void New_file_from_a_typed_path_creates_folders_and_a_class_with_namespace()
        {
            var (t, p) = SdkProject();
            using (t)
            {
                var plan = NewItemPlanner.Plan(Path.Combine(t.Root, "Api"), "Customers/Dto/CustomerDto.cs", false, p, Rules());
                Assert.True(plan.IsValid);
                Assert.Equal(new[] { Path.Combine(t.Root, "Api", "Customers"), Path.Combine(t.Root, "Api", "Customers", "Dto") }, plan.DirectoriesToCreate.ToArray());
                Assert.Contains("namespace Acme.Api.Customers.Dto;", plan.Content);
                Assert.Contains("public class CustomerDto", plan.Content);

                var result = FileOperations.ApplyCreate(plan);
                Assert.True(result.Success);
                Assert.True(File.Exists(plan.Path));
            }
        }

        [Fact]
        public void Interface_names_and_roles_give_interfaces()
        {
            var (t, p) = SdkProject();
            using (t)
            {
                var a = NewItemPlanner.Plan(Path.Combine(t.Root, "Api"), "ICustomerService.cs", false, p, Rules());
                Assert.Contains("public interface ICustomerService", a.Content);
                var b = NewItemPlanner.Plan(Path.Combine(t.Root, "Api"), "CustomerService.cs", false, p, Rules());
                Assert.Contains("public class CustomerService", b.Content);
            }
        }

        [Fact]
        public void A_bare_name_in_a_csharp_project_becomes_a_cs_file()
        {
            var (t, p) = SdkProject();
            using (t)
            {
                var plan = NewItemPlanner.Plan(Path.Combine(t.Root, "Api"), "Customer", false, p, Rules());
                Assert.EndsWith("Customer.cs", plan.Path);
            }
        }

        [Fact]
        public void Block_scoped_namespaces_follow_the_surrounding_code()
        {
            var (t, p) = SdkProject("Api/Old.cs");
            using (t)
            {
                File.WriteAllText(Path.Combine(t.Root, "Api", "Old.cs"), "namespace Acme.Api\r\n{\r\n    public class Old { }\r\n}\r\n");
                var plan = NewItemPlanner.Plan(Path.Combine(t.Root, "Api"), "Fresh.cs", false, p, Rules());
                Assert.Contains("namespace Acme.Api\r\n{", plan.Content);
                Assert.Contains("    public class Fresh", plan.Content);
            }
        }

        [Fact]
        public void New_folder_and_validation()
        {
            var (t, p) = SdkProject();
            using (t)
            {
                var folder = NewItemPlanner.Plan(Path.Combine(t.Root, "Api"), "Models/Dtos", true, p, null);
                Assert.True(folder.IsValid);
                Assert.Equal(2, folder.DirectoriesToCreate.Count);
                Assert.True(FileOperations.ApplyCreate(folder).Success);
                Assert.True(Directory.Exists(Path.Combine(t.Root, "Api", "Models", "Dtos")));

                Assert.False(NewItemPlanner.Plan(Path.Combine(t.Root, "Api"), "../escape.cs", false, p, null).IsValid);
                Assert.False(NewItemPlanner.Plan(Path.Combine(t.Root, "Api"), "bad|name.cs", false, p, null).IsValid);
                Assert.False(NewItemPlanner.Plan(Path.Combine(t.Root, "Api"), "  ", false, p, null).IsValid);
                Assert.False(NewItemPlanner.Plan(Path.Combine(t.Root, "Api"), "Api.csproj", false, p, null).IsValid); // exists
            }
        }

        [Fact]
        public void Create_reports_to_the_project_sync()
        {
            var (t, p) = SdkProject();
            using (t)
            {
                var sync = new RecordingSync();
                var plan = NewItemPlanner.Plan(Path.Combine(t.Root, "Api"), "X.cs", false, p, null);
                FileOperations.ApplyCreate(plan, sync);
                Assert.Single(sync.Changes);
                Assert.Equal(FileChangeKind.Added, sync.Changes[0].Kind);
            }
        }

        // ---- paste ----

        private sealed class RecordingSync : IProjectSync
        {
            public List<FileChange> Changes { get; } = new List<FileChange>();
            public void OnChanged(IReadOnlyList<FileChange> changes) => Changes.AddRange(changes);
        }

        [Fact]
        public void Copy_into_another_folder_keeps_the_original()
        {
            using var t = new TempTree("a/one.txt", "a/two.txt", "b/keep.txt");
            var plan = FileOperations.PlanPaste(ClipboardMode.Copy, new[] { Path.Combine(t.Root, "a", "one.txt"), Path.Combine(t.Root, "a", "two.txt") }, Path.Combine(t.Root, "b"));
            Assert.Equal(2, plan.Items.Count);
            Assert.True(FileOperations.ApplyPaste(plan).Success);
            Assert.True(File.Exists(Path.Combine(t.Root, "a", "one.txt")));
            Assert.True(File.Exists(Path.Combine(t.Root, "b", "one.txt")));
        }

        [Fact]
        public void Move_removes_the_original_and_reports_both_changes()
        {
            using var t = new TempTree("a/one.txt", "b/keep.txt");
            var sync = new RecordingSync();
            var plan = FileOperations.PlanPaste(ClipboardMode.Cut, new[] { Path.Combine(t.Root, "a", "one.txt") }, Path.Combine(t.Root, "b"));
            Assert.True(FileOperations.ApplyPaste(plan, sync).Success);
            Assert.False(File.Exists(Path.Combine(t.Root, "a", "one.txt")));
            Assert.True(File.Exists(Path.Combine(t.Root, "b", "one.txt")));
            Assert.Equal(new[] { FileChangeKind.Removed, FileChangeKind.Added }, sync.Changes.Select(c => c.Kind).ToArray());
        }

        [Fact]
        public void Name_clashes_get_a_copy_suffix_instead_of_overwriting()
        {
            using var t = new TempTree("a/Report.cs", "b/Report.cs");
            var plan = FileOperations.PlanPaste(ClipboardMode.Copy, new[] { Path.Combine(t.Root, "a", "Report.cs") }, Path.Combine(t.Root, "b"));
            Assert.True(plan.Items[0].Renamed);
            Assert.EndsWith("Report - Copy.cs", plan.Items[0].Target);
            FileOperations.ApplyPaste(plan);
            Assert.True(File.Exists(Path.Combine(t.Root, "b", "Report - Copy.cs")));
            Assert.Equal("x", File.ReadAllText(Path.Combine(t.Root, "b", "Report.cs"))); // original untouched

            var again = FileOperations.PlanPaste(ClipboardMode.Copy, new[] { Path.Combine(t.Root, "a", "Report.cs") }, Path.Combine(t.Root, "b"));
            Assert.EndsWith("Report - Copy (2).cs", again.Items[0].Target);
        }

        [Fact]
        public void Pasting_into_the_same_folder_duplicates_but_cutting_there_is_skipped()
        {
            using var t = new TempTree("a/one.txt");
            var src = Path.Combine(t.Root, "a", "one.txt");
            var copy = FileOperations.PlanPaste(ClipboardMode.Copy, new[] { src }, Path.Combine(t.Root, "a"));
            Assert.EndsWith("one - Copy.txt", copy.Items[0].Target);
            var cut = FileOperations.PlanPaste(ClipboardMode.Cut, new[] { src }, Path.Combine(t.Root, "a"));
            Assert.True(cut.IsEmpty);
            Assert.Single(cut.Skipped);
        }

        [Fact]
        public void A_folder_cannot_go_inside_itself_and_folders_copy_recursively()
        {
            using var t = new TempTree("a/inner/x.txt", "b/y.txt");
            var bad = FileOperations.PlanPaste(ClipboardMode.Copy, new[] { Path.Combine(t.Root, "a") }, Path.Combine(t.Root, "a", "inner"));
            Assert.True(bad.IsEmpty);
            Assert.Single(bad.Skipped);

            var ok = FileOperations.PlanPaste(ClipboardMode.Copy, new[] { Path.Combine(t.Root, "a") }, Path.Combine(t.Root, "b"));
            Assert.True(FileOperations.ApplyPaste(ok).Success);
            Assert.True(File.Exists(Path.Combine(t.Root, "b", "a", "inner", "x.txt")));
        }

        // ---- delete ----

        private sealed class FakeBin : IRecycleBin
        {
            public List<string> Deleted { get; } = new List<string>();
            public void Delete(string path, bool isDirectory)
            {
                Deleted.Add(path);
                if (isDirectory) Directory.Delete(path, true); else File.Delete(path);
            }
        }

        [Fact]
        public void Delete_plan_covers_files_and_folders_and_collapses_nested_items()
        {
            using var t = new TempTree("a/inner/x.txt", "a/y.txt", "b/z.txt");
            var lister = new DirectoryLister(IndexBuilder.DefaultNoise);
            var nodes = new[]
            {
                ExplorerNode.Folder("a", Path.Combine(t.Root, "a"), lister.List),
                ExplorerNode.File("x.txt", Path.Combine(t.Root, "a", "inner", "x.txt")), // inside a
                ExplorerNode.File("z.txt", Path.Combine(t.Root, "b", "z.txt")),
                ExplorerNode.Project("P", Path.Combine(t.Root, "P.csproj"), lister.List),
            };
            var plan = FileOperations.PlanDelete(nodes);
            Assert.Equal(2, plan.Items.Count);        // a (with x.txt inside) and z.txt
            Assert.Single(plan.Rejected);             // the project

            var bin = new FakeBin();
            var sync = new RecordingSync();
            Assert.True(FileOperations.ApplyDelete(plan, bin, sync).Success);
            Assert.False(Directory.Exists(Path.Combine(t.Root, "a")));
            Assert.False(File.Exists(Path.Combine(t.Root, "b", "z.txt")));
            Assert.Equal(2, sync.Changes.Count);
        }
    }
}
