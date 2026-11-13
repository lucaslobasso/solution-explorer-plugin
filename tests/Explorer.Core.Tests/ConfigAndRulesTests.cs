using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Explorer.Core.Config;
using Explorer.Core.Rules;
using Xunit;

namespace Explorer.Core.Tests
{
    public class ConfigAndRulesTests
    {
        private static NameRuleSet Defaults()
        {
            var errors = new List<string>();
            var cfg = ConfigLoader.Parse(DefaultConfig.Json, "defaults", errors)!;
            Assert.Empty(errors);
            return new NameRuleSet(cfg.NameRules);
        }

        [Theory]
        [InlineData("*.cs", "Controllers/Home.cs", true)]
        [InlineData("*.cs", "Home.cshtml", false)]
        [InlineData("**/*.js", "wwwroot/js/app.js", true)]
        [InlineData("**/*.js", "app.js", true)]
        [InlineData("Views/**", "Views/Home/Index.cshtml", true)]
        [InlineData("**/wwwroot/**", "src/Web/wwwroot/js/a.js", true)]
        [InlineData("**/wwwroot/**", "src/Web/Views/a.js", false)]
        [InlineData("Controllers/*Controller.cs", "Controllers/HomeController.cs", true)]
        [InlineData("Controllers/*Controller.cs", "Other/HomeController.cs", false)]
        public void Glob_matching(string pattern, string path, bool expected)
        {
            Assert.Equal(expected, GlobMatcher.IsMatch(pattern, path));
        }

        [Theory]
        [InlineData("CustomerController.cs", "controller", "Customer")]
        [InlineData("CustomerService.cs", "service", "Customer")]
        [InlineData("ICustomerService.cs", "serviceInterface", "Customer")]
        [InlineData("ICustomerRepository.cs", "repositoryInterface", "Customer")]
        [InlineData("OrderType.cs", "type", "Order")]
        [InlineData("src/Web/Views/Customer/Index.cshtml", "viewsFolder", "Customer")]
        [InlineData("wwwroot/js/Customer.js", "script", "Customer")]
        public void Default_roles_pick_the_right_role_and_name(string path, string role, string name)
        {
            var m = Defaults().Match(path);
            Assert.NotNull(m);
            Assert.Equal(role, m!.Value.RoleId);
            Assert.Equal(name, m.Value.Name);
        }

        [Fact]
        public void An_I_prefix_needs_an_uppercase_name_so_IndexService_is_a_plain_service()
        {
            var m = Defaults().Match("IndexService.cs");
            Assert.NotNull(m);
            Assert.Equal("service", m!.Value.RoleId);
            Assert.Equal("Index", m.Value.Name);
        }

        [Fact]
        public void Name_position_allows_smart_rename_preselection()
        {
            var m = Defaults().Match("ICustomerService.cs")!.Value;
            Assert.Equal("Customer", "ICustomerService.cs".Substring(m.NameStart, m.NameLength));
            Assert.Equal(1, m.NameStart);
        }

        [Fact]
        public void Files_without_a_role_do_not_match()
        {
            Assert.Null(Defaults().Match("Program.cs"));
            Assert.Null(Defaults().Match("readme.md"));
        }

        [Fact]
        public void Scoped_roles_only_apply_in_scope()
        {
            Assert.NotNull(Defaults().Match("wwwroot/js/Customer.js"));
            Assert.Null(Defaults().Match("tools/Customer.js"));
        }

        [Fact]
        public void Linked_files_share_a_name_across_roles()
        {
            var rules = Defaults();
            Assert.True(rules.AreLinked("feature", "Controllers/CustomerController.cs", "Services/ICustomerService.cs"));
            Assert.True(rules.AreLinked("feature", "Controllers/CustomerController.cs", "Views/Customer/Index.cshtml"));
            Assert.False(rules.AreLinked("feature", "Controllers/CustomerController.cs", "Services/OrderService.cs"));
            Assert.False(rules.AreLinked("feature", "Controllers/CustomerController.cs", "Program.cs"));
        }

        // ---- config loading and merging ----

        private static string Temp(string name = "") =>
            Path.Combine(Path.GetTempPath(), "slnexp-cfg-" + Guid.NewGuid().ToString("N") + name);

        [Fact]
        public void Defaults_alone_give_the_solution_view_and_noise()
        {
            var r = ConfigLoader.Load(null, Temp(".json"));
            Assert.Empty(r.Errors);
            Assert.Contains("solution", r.Config.Views!.Select(v => v.Id));
            Assert.Contains("bin", r.Config.Noise!);
        }

        [Fact]
        public void Comments_and_trailing_commas_are_accepted()
        {
            var dir = Temp();
            Directory.CreateDirectory(dir);
            try
            {
                File.WriteAllText(Path.Combine(dir, ConfigLoader.SharedFileName), @"{
  // my views
  ""views"": [ { ""id"": ""docs"", ""title"": ""Docs"", ""layout"": ""columns"", }, ],
}");
                var r = ConfigLoader.Load(dir, Temp(".json"));
                Assert.Empty(r.Errors);
                Assert.Equal(new[] { "solution", "changes", "branch", "pinned", "docs" }, r.Config.Views!.Select(v => v.Id).ToArray());
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void Later_layers_replace_by_id_and_disabled_removes()
        {
            var dir = Temp();
            Directory.CreateDirectory(dir);
            try
            {
                File.WriteAllText(Path.Combine(dir, ConfigLoader.SharedFileName),
                    @"{ ""views"": [ { ""id"": ""solution"", ""title"": ""Everything"" } ] }");
                File.WriteAllText(Path.Combine(dir, ConfigLoader.PersonalFileName),
                    @"{ ""nameRules"": { ""roles"": [ { ""id"": ""dto"", ""pattern"": ""x"", ""disabled"": true } ] } }");
                var r = ConfigLoader.Load(dir, Temp(".json"));
                Assert.Equal("Everything", r.Config.Views!.Single(v => v.Id == "solution").Title);
                Assert.DoesNotContain("dto", r.Config.NameRules!.Roles!.Select(x => x.Id));
                Assert.Contains("controller", r.Config.NameRules.Roles!.Select(x => x.Id));
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void A_shared_file_cannot_change_personal_settings()
        {
            var dir = Temp();
            Directory.CreateDirectory(dir);
            var user = Temp(".json");
            try
            {
                File.WriteAllText(user, @"{ ""settings"": { ""vimKeys"": true } }");
                File.WriteAllText(Path.Combine(dir, ConfigLoader.SharedFileName), @"{ ""settings"": { ""vimKeys"": false, ""viewStrip"": ""left"" } }");
                var r = ConfigLoader.Load(dir, user);
                Assert.True(r.Config.Settings!.VimKeys);
                Assert.Null(r.Config.Settings.ViewStrip);

                File.WriteAllText(Path.Combine(dir, ConfigLoader.PersonalFileName), @"{ ""settings"": { ""viewStrip"": ""bottom"" } }");
                r = ConfigLoader.Load(dir, user);
                Assert.True(r.Config.Settings!.VimKeys);
                Assert.Equal("bottom", r.Config.Settings.ViewStrip);
            }
            finally { Directory.Delete(dir, true); File.Delete(user); }
        }

        [Fact]
        public void A_broken_file_reports_an_error_and_the_rest_still_applies()
        {
            var dir = Temp();
            Directory.CreateDirectory(dir);
            try
            {
                File.WriteAllText(Path.Combine(dir, ConfigLoader.SharedFileName), "{ this is not json");
                var r = ConfigLoader.Load(dir, Temp(".json"));
                Assert.Single(r.Errors);
                Assert.Contains(ConfigLoader.SharedFileName, r.Errors[0]);
                Assert.Contains("solution", r.Config.Views!.Select(v => v.Id));
            }
            finally { Directory.Delete(dir, true); }
        }
    }
}
