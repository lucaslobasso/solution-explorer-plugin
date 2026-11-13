using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Explorer.Core.Indexing;
using Explorer.Core.Rules;

namespace Explorer.Core.Operations
{
    public sealed class RenameProposal
    {
        public string OldPath { get; set; } = "";
        /// <summary>Just the new name of the file or folder (no directory). Editable before applying.</summary>
        public string NewName { get; set; } = "";
        public bool IsFolder { get; set; }
        public string RoleId { get; set; } = "";
        public bool Selected { get; set; } = true;
        /// <summary>Why this cannot be applied as is (the target already exists), or null.</summary>
        public string? Conflict { get; set; }

        public string OldName => Path.GetFileName(OldPath.TrimEnd('\\'));
        public string NewPath => Path.Combine(Path.GetDirectoryName(OldPath.TrimEnd('\\')) ?? "", NewName);
    }

    /// <summary>
    /// After a file is renamed, find the other files and folders of the same feature and propose how they would be
    /// renamed (spec section 5): rename Customer to Client and CustomerService, ICustomerRepository and the Views/Customer
    /// folder each get a proposed new name. Pure planning; nothing is changed until the user confirms.
    /// </summary>
    public static class LinkedRenamePlanner
    {
        public static List<RenameProposal> Plan(FileIndex index, NameRuleSet rules, string renamedFullPath, string oldFileName, string newFileName)
        {
            var proposals = new List<RenameProposal>();
            var oldMatch = rules.Match(oldFileName);
            var newMatch = rules.Match(newFileName);
            if (oldMatch == null || newMatch == null) return proposals;
            if (!string.Equals(oldMatch.Value.RoleId, newMatch.Value.RoleId, StringComparison.OrdinalIgnoreCase)) return proposals;

            var group = rules.GroupContaining(oldMatch.Value.RoleId);
            if (group == null) return proposals;

            var oldCustom = oldMatch.Value.Name;
            var newCustom = newMatch.Value.Name;
            if (string.Equals(oldCustom, newCustom, StringComparison.Ordinal)) return proposals;

            var seenFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < index.FileCount; i++)
            {
                var rel = index.RelativePath(i);
                var m = rules.Match(rel);
                if (m == null) continue;
                if (!rules.IsRoleInGroup(group, m.Value.RoleId)) continue;
                if (!string.Equals(m.Value.Name, oldCustom, StringComparison.OrdinalIgnoreCase)) continue;

                var fullPath = index.FilePath(i);
                if (string.Equals(fullPath, renamedFullPath, StringComparison.OrdinalIgnoreCase)) continue;

                if (m.Value.InFileName)
                {
                    var fileName = index.FileName(i);
                    var renamed = fileName.Substring(0, m.Value.NameStart) + newCustom + fileName.Substring(m.Value.NameStart + m.Value.NameLength);
                    proposals.Add(new RenameProposal { OldPath = fullPath, NewName = renamed, IsFolder = false, RoleId = m.Value.RoleId });
                }
                else
                {
                    // The custom part is a folder (Views/Customer/...): propose renaming that folder once.
                    var end = m.Value.NameStart + m.Value.NameLength;
                    var startsOnBoundary = m.Value.NameStart == 0 || rel[m.Value.NameStart - 1] == '/';
                    var endsOnBoundary = end < rel.Length && rel[end] == '/';
                    if (!startsOnBoundary || !endsOnBoundary) continue;

                    var folderRel = rel.Substring(0, end);
                    var folderFull = fullPath.Substring(0, fullPath.Length - (rel.Length - folderRel.Length));
                    if (!seenFolders.Add(folderFull)) continue;
                    proposals.Add(new RenameProposal { OldPath = folderFull, NewName = newCustom, IsFolder = true, RoleId = m.Value.RoleId });
                }
            }

            foreach (var p in proposals)
            {
                if (File.Exists(p.NewPath) || Directory.Exists(p.NewPath))
                {
                    p.Conflict = "\"" + p.NewName + "\" already exists";
                    p.Selected = false;
                }
            }

            // Files first, folders last: renaming a folder changes the path of the files inside it.
            return proposals.OrderBy(p => p.IsFolder ? 1 : 0).ThenBy(p => p.OldPath, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }
}
