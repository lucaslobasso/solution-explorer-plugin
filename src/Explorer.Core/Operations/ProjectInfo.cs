using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace Explorer.Core.Operations
{
    /// <summary>What the explorer needs to know about a .csproj: where it lives, how files join it, its root namespace.</summary>
    public sealed class ProjectInfo
    {
        private ProjectInfo(string path, bool sdk, string rootNamespace)
        {
            Path = path; IsSdkStyle = sdk; RootNamespace = rootNamespace;
        }

        public string Path { get; }
        public string Directory => System.IO.Path.GetDirectoryName(Path) ?? "";
        public string Name => System.IO.Path.GetFileNameWithoutExtension(Path);
        /// <summary>SDK-style projects include files by globbing; older ones list every file in the project file.</summary>
        public bool IsSdkStyle { get; }
        public string RootNamespace { get; }
        public bool IsCSharp => Path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase);

        public static ProjectInfo Read(string projectFile)
        {
            var fallback = System.IO.Path.GetFileNameWithoutExtension(projectFile);
            try
            {
                var doc = XDocument.Load(projectFile);
                var root = doc.Root;
                if (root == null) return new ProjectInfo(projectFile, false, fallback);
                var sdk = root.Attribute("Sdk") != null || root.Elements().Any(e => e.Name.LocalName == "Import" && ((string?)e.Attribute("Sdk")) != null);
                var rootNs = root.Descendants().FirstOrDefault(e => e.Name.LocalName == "RootNamespace")?.Value?.Trim();
                return new ProjectInfo(projectFile, sdk, string.IsNullOrEmpty(rootNs) ? fallback : rootNs!);
            }
            catch (Exception ex) when (ex is IOException || ex is System.Xml.XmlException || ex is UnauthorizedAccessException)
            {
                return new ProjectInfo(projectFile, true, fallback);
            }
        }
    }
}
