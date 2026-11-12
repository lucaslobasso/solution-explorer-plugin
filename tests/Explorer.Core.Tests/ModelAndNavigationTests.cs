using System;
using System.IO;
using System.Linq;
using Explorer.Core.Indexing;
using Explorer.Core.Model;
using Explorer.Core.ViewModels;
using Xunit;

namespace Explorer.Core.Tests
{
    public class ModelAndNavigationTests
    {
        private static readonly DirectoryLister Lister = new DirectoryLister(IndexBuilder.DefaultNoise);

        private static TempTree SampleSolution()
        {
            var t = new TempTree(
                "src/Api/Api.csproj", "src/Api/Controllers/CustomerController.cs", "src/Api/bin/x.dll",
                "src/Dal/Dal.csproj", "src/Dal/CustomerRepository.cs",
                "docs/Docs/Docs.csproj", "docs/Docs/readme.md");
            File.WriteAllText(Path.Combine(t.Root, "Sample.sln"),
@"Microsoft Visual Studio Solution File, Format Version 12.00
Project(""{2150E333-8FDC-42A3-9474-1A3956D46DE8}"") = ""Backend"", ""Backend"", ""{AAAAAAAA-0000-0000-0000-000000000001}""
EndProject
Project(""{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}"") = ""Api"", ""src\Api\Api.csproj"", ""{AAAAAAAA-0000-0000-0000-000000000002}""
EndProject
Project(""{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}"") = ""Dal"", ""src\Dal\Dal.csproj"", ""{AAAAAAAA-0000-0000-0000-000000000003}""
EndProject
Project(""{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}"") = ""Docs"", ""docs\Docs\Docs.csproj"", ""{AAAAAAAA-0000-0000-0000-000000000004}""
EndProject
Global
	GlobalSection(NestedProjects) = preSolution
		{AAAAAAAA-0000-0000-0000-000000000002} = {AAAAAAAA-0000-0000-0000-000000000001}
		{AAAAAAAA-0000-0000-0000-000000000003} = {AAAAAAAA-0000-0000-0000-000000000001}
	EndGlobalSection
EndGlobal
");
            return t;
        }

        [Fact]
        public void Reads_sln_with_solution_folder_nesting()
        {
            using var t = SampleSolution();
            var sln = SolutionReader.Load(Path.Combine(t.Root, "Sample.sln"), Lister);
            Assert.Equal(new[] { "Backend", "Docs" }, sln.Roots.Select(r => r.Name).ToArray());
            Assert.Equal(NodeKind.SolutionFolder, sln.Roots[0].Kind);
            Assert.Equal(new[] { "Api", "Dal" }, sln.Roots[0].GetChildren().Select(c => c.Name).ToArray());
            Assert.Equal(3, sln.Projects.Count);
        }

        [Fact]
        public void Content_roots_drop_nested_directories()
        {
            using var t = SampleSolution();
            var sln = SolutionReader.Load(Path.Combine(t.Root, "Sample.sln"), Lister);
            var roots = sln.ContentRoots().Select(r => r.Substring(t.Root.Length + 1)).OrderBy(x => x).ToArray();
            Assert.Equal(new[] { @"docs\Docs", @"src\Api", @"src\Dal" }, roots);
        }

        [Fact]
        public void Reads_slnx()
        {
            using var t = new TempTree("src/Api/Api.csproj", "Web/Web.csproj");
            File.WriteAllText(Path.Combine(t.Root, "S.slnx"),
                "<Solution><Folder Name=\"/src/\"><Project Path=\"src/Api/Api.csproj\" /></Folder><Project Path=\"Web/Web.csproj\" /></Solution>");
            var sln = SolutionReader.Load(Path.Combine(t.Root, "S.slnx"), Lister);
            Assert.Equal(new[] { "src", "Web" }, sln.Roots.Select(r => r.Name).ToArray());
            Assert.Equal("Api", sln.Roots[0].GetChildren().Single().Name);
        }

        [Fact]
        public void Project_lists_folders_first_and_hides_noise()
        {
            using var t = SampleSolution();
            var sln = SolutionReader.Load(Path.Combine(t.Root, "Sample.sln"), Lister);
            var api = sln.Projects.First(p => p.Name == "Api");
            Assert.Equal(new[] { "Controllers", "Api.csproj" }, api.GetChildren().Select(c => c.Name).ToArray());
        }

        [Fact]
        public void Keyboard_navigation_drills_through_columns_and_opens_files()
        {
            using var t = SampleSolution();
            var sln = SolutionReader.Load(Path.Combine(t.Root, "Sample.sln"), Lister);
            var vm = new ColumnsViewModel(sln.Roots);
            string? opened = null;
            vm.OpenFileRequested += p => opened = p;

            // Starts on the first root ("Backend"), which shows its children in a second column.
            Assert.Equal(2, vm.Columns.Count);
            Assert.Equal("Backend", vm.CurrentNode!.Name);

            vm.MoveRight();                                   // into Api
            Assert.Equal("Api", vm.CurrentNode!.Name);
            Assert.Equal(3, vm.Columns.Count);                // Api's children appear
            vm.MoveRight();                                   // into Controllers (folders first)
            Assert.Equal("Controllers", vm.CurrentNode!.Name);
            vm.MoveRight();                                   // into the controller file
            Assert.Equal("CustomerController.cs", vm.CurrentNode!.Name);
            Assert.Equal(NodeKind.File, vm.CurrentNode.Kind);

            vm.Activate();
            Assert.EndsWith("CustomerController.cs", opened);

            vm.MoveLeft(); vm.MoveLeft();
            Assert.Equal("Api", vm.CurrentNode!.Name);
            vm.MoveSelection(1);                              // Api -> Dal
            Assert.Equal("Dal", vm.CurrentNode!.Name);
            Assert.Equal("Dal", vm.Columns.Last().Owner!.Name); // columns follow the selection
        }

        [Fact]
        public void Selection_is_clamped_at_the_ends()
        {
            using var t = SampleSolution();
            var vm = new ColumnsViewModel(SolutionReader.Load(Path.Combine(t.Root, "Sample.sln"), Lister).Roots);
            vm.MoveSelection(-5);
            Assert.Equal(0, vm.Columns[0].SelectedIndex);
            vm.MoveSelection(99);
            Assert.Equal(1, vm.Columns[0].SelectedIndex);
        }

        [Fact]
        public void Refresh_picks_up_new_files_and_keeps_selection()
        {
            using var t = SampleSolution();
            var sln = SolutionReader.Load(Path.Combine(t.Root, "Sample.sln"), Lister);
            var vm = new ColumnsViewModel(sln.Roots);
            vm.MoveRight();                                   // Api selected, its children shown
            var before = vm.Columns.Last().Items.Count;

            File.WriteAllText(Path.Combine(t.Root, "src", "Api", "NewFile.cs"), "x");
            vm.Refresh();

            Assert.Equal(before + 1, vm.Columns.Last().Items.Count);
            Assert.Equal("Api", vm.CurrentNode!.Name);
        }
    }
}
