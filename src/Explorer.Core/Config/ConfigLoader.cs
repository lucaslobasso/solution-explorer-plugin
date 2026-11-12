using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;

namespace Explorer.Core.Config
{
    public sealed class ConfigLoadResult
    {
        public ConfigLoadResult(ExplorerConfig config, IReadOnlyList<string> errors, IReadOnlyList<string> sources)
        {
            Config = config; Errors = errors; Sources = sources;
        }
        public ExplorerConfig Config { get; }
        /// <summary>One line per problem, with file and position. Files that failed are skipped, the rest still apply.</summary>
        public IReadOnlyList<string> Errors { get; }
        public IReadOnlyList<string> Sources { get; }
    }

    /// <summary>
    /// Loads and merges the config layers, lowest to highest (PLAN.md 2.5): built-in defaults, user-wide,
    /// shared next to the solution, personal for this solution. Comments and trailing commas are allowed.
    /// </summary>
    public static class ConfigLoader
    {
        public const string SharedFileName = ".slnexplorer.json";
        public const string PersonalFileName = ".slnexplorer.user.json";

        public static string UserConfigPath =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SolutionExplorerPlugin", "config.json");

        public static ConfigLoadResult Load(string? solutionDirectory, string? userConfigPath = null)
        {
            var errors = new List<string>();
            var sources = new List<string> { "(built-in defaults)" };
            var defaults = Parse(DefaultConfig.Json, "(built-in defaults)", errors)!;

            var user = TryLoadFile(userConfigPath ?? UserConfigPath, errors, sources);
            ExplorerConfig? shared = null, personal = null;
            if (!string.IsNullOrEmpty(solutionDirectory))
            {
                shared = TryLoadFile(Path.Combine(solutionDirectory!, SharedFileName), errors, sources);
                personal = TryLoadFile(Path.Combine(solutionDirectory!, PersonalFileName), errors, sources);
            }

            // Personal settings only ever come from the user-wide and personal files.
            if (shared != null) shared.Settings = null;

            var merged = Merge(Merge(Merge(defaults, user), shared), personal);
            return new ConfigLoadResult(merged, errors, sources);
        }

        public static ExplorerConfig? Parse(string json, string sourceName, List<string> errors)
        {
            try
            {
                var settings = new JsonSerializerSettings
                {
                    MissingMemberHandling = MissingMemberHandling.Ignore,
                    NullValueHandling = NullValueHandling.Ignore,
                };
                var cfg = JsonConvert.DeserializeObject<ExplorerConfig>(json, settings);
                if (cfg == null) errors.Add(sourceName + ": file is empty");
                return cfg;
            }
            catch (JsonException ex)
            {
                errors.Add(sourceName + ": " + ex.Message);
                return null;
            }
        }

        private static ExplorerConfig? TryLoadFile(string path, List<string> errors, List<string> sources)
        {
            try
            {
                if (!File.Exists(path)) return null;
                var cfg = Parse(File.ReadAllText(path), path, errors);
                if (cfg != null) sources.Add(path);
                return cfg;
            }
            catch (IOException ex) { errors.Add(path + ": " + ex.Message); return null; }
            catch (UnauthorizedAccessException ex) { errors.Add(path + ": " + ex.Message); return null; }
        }

        /// <summary>Later layer wins: lists of items merge by id (and "disabled" removes), noise is replaced, settings merge per key.</summary>
        public static ExplorerConfig Merge(ExplorerConfig lower, ExplorerConfig? higher)
        {
            if (higher == null) return lower;
            var result = new ExplorerConfig
            {
                Version = Math.Max(lower.Version, higher.Version),
                Noise = higher.Noise ?? lower.Noise,
                Views = MergeById(lower.Views, higher.Views, v => v.Id, v => v.Disabled),
                Repos = MergeDict(lower.Repos, higher.Repos),
                NameRules = new NameRulesConfig
                {
                    Roles = MergeById(lower.NameRules?.Roles, higher.NameRules?.Roles, r => r.Id, r => r.Disabled),
                    Links = MergeById(lower.NameRules?.Links, higher.NameRules?.Links, l => l.Id, l => l.Disabled),
                },
                Settings = MergeSettings(lower.Settings, higher.Settings),
            };
            return result;
        }

        private static List<T>? MergeById<T>(List<T>? lower, List<T>? higher, Func<T, string> id, Func<T, bool> disabled)
        {
            if (lower == null && higher == null) return null;
            var order = new List<string>();
            var map = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in (lower ?? new List<T>()).Concat(higher ?? new List<T>()))
            {
                var key = id(item);
                if (!map.ContainsKey(key)) order.Add(key);
                map[key] = item;
            }
            return order.Select(k => map[k]).Where(i => !disabled(i)).ToList();
        }

        private static Dictionary<string, RepoConfig>? MergeDict(Dictionary<string, RepoConfig>? lower, Dictionary<string, RepoConfig>? higher)
        {
            if (lower == null) return higher;
            if (higher == null) return lower;
            var d = new Dictionary<string, RepoConfig>(lower, StringComparer.OrdinalIgnoreCase);
            foreach (var kv in higher) d[kv.Key] = kv.Value;
            return d;
        }

        private static SettingsConfig? MergeSettings(SettingsConfig? lower, SettingsConfig? higher)
        {
            if (lower == null) return higher;
            if (higher == null) return lower;
            return new SettingsConfig
            {
                VimKeys = higher.VimKeys ?? lower.VimKeys,
                LinkedRename = higher.LinkedRename ?? lower.LinkedRename,
                ViewStrip = higher.ViewStrip ?? lower.ViewStrip,
                WindowMode = higher.WindowMode ?? lower.WindowMode,
            };
        }
    }
}
