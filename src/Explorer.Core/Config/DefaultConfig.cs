namespace Explorer.Core.Config
{
    /// <summary>The built-in layer: the plain "Solution" view and common .NET name rules.</summary>
    public static class DefaultConfig
    {
        public const string Json = @"{
  ""version"": 1,
  ""noise"": [""bin"", ""obj"", ""node_modules"", "".git"", "".vs"", ""packages"", ""TestResults"", "".idea""],
  ""nameRules"": {
    ""roles"": [
      { ""id"": ""controller"",       ""pattern"": ""{name}Controller.cs"" },
      { ""id"": ""service"",          ""pattern"": ""{name}Service.cs"" },
      { ""id"": ""serviceInterface"", ""pattern"": ""I{name}Service.cs"", ""newFile"": ""interface"" },
      { ""id"": ""repository"",       ""pattern"": ""{name}Repository.cs"" },
      { ""id"": ""repositoryInterface"", ""pattern"": ""I{name}Repository.cs"", ""newFile"": ""interface"" },
      { ""id"": ""dto"",              ""pattern"": ""{name}Dto.cs"" },
      { ""id"": ""viewModel"",        ""pattern"": ""{name}ViewModel.cs"" },
      { ""id"": ""type"",             ""pattern"": ""{name}Type.cs"" },
      { ""id"": ""tests"",            ""pattern"": ""{name}Tests.cs"" },
      { ""id"": ""test"",             ""pattern"": ""{name}Test.cs"" },
      { ""id"": ""viewsFolder"",      ""pattern"": ""Views/{name}/*"" },
      { ""id"": ""script"",           ""pattern"": ""{name}.js"",  ""scope"": ""**/wwwroot/**"" },
      { ""id"": ""style"",            ""pattern"": ""{name}.css"", ""scope"": ""**/wwwroot/**"" }
    ],
    ""links"": [
      { ""id"": ""feature"", ""roles"": [""controller"", ""service"", ""serviceInterface"", ""repository"", ""repositoryInterface"",
                                       ""dto"", ""viewModel"", ""type"", ""tests"", ""test"", ""viewsFolder"", ""script"", ""style""] }
    ]
  },
  ""views"": [
    {
      ""id"": ""solution"", ""title"": ""Solution"", ""layout"": ""columns"",
      ""columns"": [
        { ""type"": ""drill"", ""source"": ""solutionFolders"" },
        { ""type"": ""drill"", ""source"": ""projects"" },
        { ""type"": ""drill"", ""source"": ""children"", ""repeat"": true }
      ]
    },
    { ""id"": ""changes"", ""title"": ""Changes"", ""type"": ""changes"", ""mode"": ""uncommitted"" },
    { ""id"": ""branch"",  ""title"": ""Branch"",  ""type"": ""changes"", ""mode"": ""branch"" },
    { ""id"": ""pinned"",  ""title"": ""Pinned"",  ""type"": ""pinned"" }
  ]
}";
    }
}
