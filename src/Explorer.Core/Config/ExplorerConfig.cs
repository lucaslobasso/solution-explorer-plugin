using System.Collections.Generic;

namespace Explorer.Core.Config
{
    /// <summary>One config file's content (PLAN.md 2.4). Every field is optional so layers can be merged.</summary>
    public sealed class ExplorerConfig
    {
        public int Version { get; set; } = 1;
        /// <summary>Folder names never listed or indexed. Replaced (not merged) by a later layer that sets it.</summary>
        public List<string>? Noise { get; set; }
        public NameRulesConfig? NameRules { get; set; }
        public List<ViewConfig>? Views { get; set; }
        public Dictionary<string, RepoConfig>? Repos { get; set; }
        /// <summary>Personal settings; only honoured from the user-wide and personal files, never a shared one.</summary>
        public SettingsConfig? Settings { get; set; }
    }

    public sealed class NameRulesConfig
    {
        public List<RoleConfig>? Roles { get; set; }
        public List<LinkGroupConfig>? Links { get; set; }
    }

    public sealed class RoleConfig
    {
        public string Id { get; set; } = "";
        /// <summary>Like "{name}Controller.cs" or "Views/{name}/*". {name} captures the custom part.</summary>
        public string Pattern { get; set; } = "";
        /// <summary>Optional glob the project-relative path must also match, e.g. "**/wwwroot/js/**".</summary>
        public string? Scope { get; set; }
        /// <summary>Shape of a newly created file: class, interface, enum or record.</summary>
        public string? NewFile { get; set; }
        public bool Disabled { get; set; }
    }

    public sealed class LinkGroupConfig
    {
        public string Id { get; set; } = "";
        public List<string> Roles { get; set; } = new List<string>();
        public bool Disabled { get; set; }
    }

    public sealed class ViewConfig
    {
        public string Id { get; set; } = "";
        public string? Title { get; set; }
        /// <summary>"columns" (default) or "tree".</summary>
        public string Layout { get; set; } = "columns";
        /// <summary>"changes" makes this the git Changes view (see <see cref="Mode"/>). Anything else is a file view.</summary>
        public string? Type { get; set; }
        /// <summary>For a Changes view: "uncommitted" (default) or "branch" (everything since the base branch).</summary>
        public List<ColumnConfig>? Columns { get; set; }
        public LinkedConfig? Linked { get; set; }
        public BindConfig? Bind { get; set; }
        public List<string>? Noise { get; set; }
        public string? Mode { get; set; }
        public bool Disabled { get; set; }
    }

    public sealed class ColumnConfig
    {
        /// <summary>"drill": children of the previous selection. "list": an independent list of files.</summary>
        public string Type { get; set; } = "list";
        /// <summary>For drill columns: solutionFolders, projects or children.</summary>
        public string? Source { get; set; }
        public string? Title { get; set; }
        public bool Repeat { get; set; }
        public BindConfig? Bind { get; set; }
    }

    public sealed class BindConfig
    {
        public string? Project { get; set; }
        public string? SolutionFolder { get; set; }
        public string? Repo { get; set; }
        /// <summary>Relative to the project, or to the solution when no project is given.</summary>
        public string? Path { get; set; }
        public List<string>? Include { get; set; }
        public List<string>? Exclude { get; set; }
    }

    public sealed class LinkedConfig
    {
        public string Group { get; set; } = "";
        /// <summary>"highlight" (default) or "filter".</summary>
        public string Mode { get; set; } = "highlight";
    }

    public sealed class RepoConfig
    {
        public string? BaseBranch { get; set; }
    }

    public sealed class SettingsConfig
    {
        public bool? VimKeys { get; set; }
        /// <summary>After renaming a file, propose renaming the related files too (default on; the proposal can be declined).</summary>
        public bool? LinkedRename { get; set; }
        /// <summary>top, bottom, left or right.</summary>
        public string? ViewStrip { get; set; }
        /// <summary>"tab" (default) or "toggle".</summary>
        public string? WindowMode { get; set; }
    }
}
