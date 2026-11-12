using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Explorer.Core.Config;
using Explorer.Core.Indexing;
using Explorer.Core.Operations;
using Explorer.Core.Rules;
using Xunit;

namespace Explorer.Core.Tests
{
    public class LinkedRenameTests
    {
        private static NameRuleSet Rules()
        {
            var errors = new List<string>();
            return new NameRuleSet(ConfigLoader.Parse(DefaultConfig.Json, "d", errors)!.NameRules);
        }

        private static (TempTree tree, FileIndex index) Feature(params string[] extra)
        {
            var files = new List<string>
            {
                "Controllers/CustomerController.cs", "Controllers/OrderController.cs",
                "Services/CustomerService.cs", "Services/ICustomerService.cs", "Services/OrderService.cs",
                "Data/CustomerRepository.cs",
                "Views/Customer/Index.cshtml", "Views/Customer/Edit.cshtml", "Views/Order/Index.cshtml",
                "wwwroot/js/Customer.js",
                "Program.cs",
            };
            files.AddRange(extra);
            var t = new TempTree(files.ToArray());
            return (t, new IndexBuilder().Build(new[] { t.Root }));
        }

        [Fact]
        public void Renaming_a_controller_proposes_the_whole_feature()
        {
            var (t, index) = Feature();
            using (t)
            {
                var renamed = Path.Combine(t.Root, "Controllers", "CustomerController.cs");
                var plan = LinkedRenamePlanner.Plan(index, Rules(), renamed, "CustomerController.cs", "ClientController.cs");

                var byOld = plan.ToDictionary(p => Path.GetFileName(p.OldPath), p => p.NewName);
                Assert.Equal("ClientService.cs", byOld["CustomerService.cs"]);
                Assert.Equal("IClientService.cs", byOld["ICustomerService.cs"]);
                Assert.Equal("ClientRepository.cs", byOld["CustomerRepository.cs"]);
                Assert.Equal("Client.js", byOld["Customer.js"]);
                Assert.Equal("Client", byOld["Customer"]);          // the Views/Customer folder, proposed once
                Assert.Equal(5, plan.Count);
                Assert.DoesNotContain(plan, p => p.OldName.Contains("Order"));
                Assert.DoesNotContain(plan, p => p.OldPath == renamed);
            }
        }

        [Fact]
        public void Folders_come_last_so_file_paths_stay_valid_while_applying()
        {
            var (t, index) = Feature();
            using (t)
            {
                var plan = LinkedRenamePlanner.Plan(index, Rules(), Path.Combine(t.Root, "Controllers", "CustomerController.cs"), "CustomerController.cs", "ClientController.cs");
                var firstFolder = plan.FindIndex(p => p.IsFolder);
                Assert.True(firstFolder > 0);
                Assert.All(plan.Skip(firstFolder), p => Assert.True(p.IsFolder));
                Assert.True(plan.Single(p => p.IsFolder).OldPath.EndsWith(Path.Combine("Views", "Customer")));
            }
        }

        [Fact]
        public void A_name_that_is_already_taken_is_flagged_and_unselected()
        {
            var (t, index) = Feature("Services/ClientService.cs");
            using (t)
            {
                var plan = LinkedRenamePlanner.Plan(index, Rules(), Path.Combine(t.Root, "Controllers", "CustomerController.cs"), "CustomerController.cs", "ClientController.cs");
                var service = plan.Single(p => p.OldName == "CustomerService.cs");
                Assert.NotNull(service.Conflict);
                Assert.False(service.Selected);
                Assert.True(plan.Where(p => p != service).All(p => p.Selected));
            }
        }

        [Fact]
        public void Nothing_is_proposed_when_the_roles_differ_or_the_name_is_unchanged()
        {
            var (t, index) = Feature();
            using (t)
            {
                var path = Path.Combine(t.Root, "Controllers", "CustomerController.cs");
                // Controller -> Service is a different role: the rule engine cannot tell what "the name" is.
                Assert.Empty(LinkedRenamePlanner.Plan(index, Rules(), path, "CustomerController.cs", "CustomerService.cs"));
                // Only the extension-less stem is unchanged.
                Assert.Empty(LinkedRenamePlanner.Plan(index, Rules(), path, "CustomerController.cs", "CustomerController.cs"));
                // A file with no role at all.
                Assert.Empty(LinkedRenamePlanner.Plan(index, Rules(), Path.Combine(t.Root, "Program.cs"), "Program.cs", "Main.cs"));
            }
        }

        [Fact]
        public void Proposals_can_be_edited_before_applying()
        {
            var (t, index) = Feature();
            using (t)
            {
                var plan = LinkedRenamePlanner.Plan(index, Rules(), Path.Combine(t.Root, "Controllers", "CustomerController.cs"), "CustomerController.cs", "ClientController.cs");
                var p = plan.Single(x => x.OldName == "CustomerRepository.cs");
                p.NewName = "ClientStore.cs";
                Assert.EndsWith(Path.Combine("Data", "ClientStore.cs"), p.NewPath);
            }
        }

        [Fact]
        public void Group_lookup_and_name_positions()
        {
            var rules = Rules();
            Assert.Equal("feature", rules.GroupContaining("controller"));
            Assert.Null(rules.GroupContaining("nope"));
            var folder = rules.Match("Views/Customer/Index.cshtml")!.Value;
            Assert.False(folder.InFileName);
            Assert.Equal("Views/Customer/Index.cshtml".Substring(folder.NameStart, folder.NameLength), "Customer");
            Assert.True(rules.Match("ICustomerService.cs")!.Value.InFileName);
        }
    }
}
