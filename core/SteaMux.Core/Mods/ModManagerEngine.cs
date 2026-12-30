using System.Text.Json;

namespace SteaMux.Core.Mods;

public enum ModPartitionKind
{
    CorePrerequisiteLibrary = 0,
    GameplayAndContent = 1,
}

public enum ModSourceKind
{
    SteamWorkshop,
    NexusMods,
    LocalArchive,
}

public sealed record ModDependencyRef(
    string RequiredModId,
    string DisplayName,
    string? MinimumVersion = null,
    string? RemoteDownloadId = null);

public sealed record InstalledModEntry(
    uint AppId,
    string ModId,
    string OriginalTitle,
    string Version,
    string DiskFolderName,
    ModSourceKind Source,
    bool Enabled,
    bool ExplicitCoreLibraryFlag,
    IReadOnlyList<ModDependencyRef> Dependencies);

public sealed record EnrichedModViewItem(
    InstalledModEntry Mod,
    string EffectiveDisplayName,
    string? UserAliasRemark,
    ModPartitionKind Partition,
    bool HasWarningBorder,
    IReadOnlyList<string> MissingOrDisabledPrerequisiteIds,
    int LoadOrderIndex);

public sealed record partitionedModListView(
    uint AppId,
    IReadOnlyList<EnrichedModViewItem> CoreLibraries,
    IReadOnlyList<EnrichedModViewItem> GameplayMods,
    IReadOnlyList<ModDependencyRef> OneClickMissingPrerequisites);

/// <summary>
/// Strictly per-game isolated Mod Management Engine implementing:
/// 1. Automatic classification into "前置核心库" (pinned top) vs "玩法与内容模组".
/// 2. Non-destructive Chinese Alias / Remark ("改备注") stored in mod_aliases.json (never renames disk folders!).
/// 3. Recursive missing/disabled prerequisite detection with yellow warning border &amp; 1-click dependency batch plan.
/// 4. Deterministic Kahn's algorithm topological load-order sorting.
/// </summary>
public sealed class ModManagerEngine
{
    private static readonly string[] KnownCoreFrameworkKeywords =
    [
        "baselib",
        "modthespire",
        "sts2moddingapi",
        "smapi",
        "contentpatcher",
        "spacecore",
        "genericmodconfigmenu",
        "farmtypemanager",
        "bepinex",
        "harmony",
        "csffmodframework",
        "modloader",
        "framework",
        "corelib",
    ];

    private readonly string _gamesWorkspaceRoot;

    public ModManagerEngine(string gamesWorkspaceRoot)
    {
        _gamesWorkspaceRoot = gamesWorkspaceRoot;
        Directory.CreateDirectory(_gamesWorkspaceRoot);
    }

    public string GetIsolatedModDirectory(uint appId)
    {
        var path = Path.Combine(_gamesWorkspaceRoot, appId.ToString(), "mods");
        Directory.CreateDirectory(path);
        return path;
    }

    public void SetLocalAlias(uint appId, string modId, string? chineseAliasRemark)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modId);
        var map = LoadAliasMap(appId);
        var trimmed = chineseAliasRemark?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmed))
        {
            map.Remove(modId);
        }
        else
        {
            map[modId] = trimmed;
        }

        SaveAliasMap(appId, map);
    }

    public IReadOnlyDictionary<string, string> GetLocalAliases(uint appId) => LoadAliasMap(appId);

    public static ModPartitionKind ClassifyPartition(
        InstalledModEntry mod,
        IReadOnlySet<string> allReferencedDependencyIds)
    {
        if (mod.ExplicitCoreLibraryFlag || allReferencedDependencyIds.Contains(mod.ModId))
        {
            return ModPartitionKind.CorePrerequisiteLibrary;
        }

        var normalizedId = mod.ModId.Replace("_", "", StringComparison.Ordinal)
            .Replace("-", "", StringComparison.Ordinal)
            .Replace(".", "", StringComparison.Ordinal)
            .ToLowerInvariant();
        var normalizedTitle = mod.OriginalTitle.Replace(" ", "", StringComparison.Ordinal).ToLowerInvariant();

        if (KnownCoreFrameworkKeywords.Any(k => normalizedId.Contains(k, StringComparison.Ordinal) ||
                                                normalizedTitle.Contains(k, StringComparison.Ordinal)))
        {
            return ModPartitionKind.CorePrerequisiteLibrary;
        }

        return ModPartitionKind.GameplayAndContent;
    }

    public static IReadOnlyList<InstalledModEntry> SortTopologically(IReadOnlyList<InstalledModEntry> mods)
    {
        if (mods.Count <= 1)
        {
            return mods;
        }

        var byId = mods.ToDictionary(m => m.ModId, StringComparer.OrdinalIgnoreCase);
        var inDegree = mods.ToDictionary(m => m.ModId, _ => 0, StringComparer.OrdinalIgnoreCase);
        var dependents = mods.ToDictionary(m => m.ModId, _ => new List<string>(), StringComparer.OrdinalIgnoreCase);

        foreach (var mod in mods)
        {
            foreach (var dep in mod.Dependencies)
            {
                if (byId.ContainsKey(dep.RequiredModId) &&
                    !string.Equals(dep.RequiredModId, mod.ModId, StringComparison.OrdinalIgnoreCase))
                {
                    dependents[dep.RequiredModId].Add(mod.ModId);
                    inDegree[mod.ModId]++;
                }
            }
        }

        var ready = new SortedSet<string>(
            inDegree.Where(kv => kv.Value == 0).Select(kv => kv.Key),
            StringComparer.OrdinalIgnoreCase);

        var sorted = new List<InstalledModEntry>(mods.Count);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        while (ready.Count > 0)
        {
            var nextId = ready.Min!;
            ready.Remove(nextId);
            if (!visited.Add(nextId))
            {
                continue;
            }

            sorted.Add(byId[nextId]);
            foreach (var childId in dependents[nextId])
            {
                inDegree[childId]--;
                if (inDegree[childId] == 0)
                {
                    ready.Add(childId);
                }
            }
        }

        // Deterministic cycle fallback so broken user mod manifests never hang launcher startup
        foreach (var remaining in mods.OrderBy(m => m.ModId, StringComparer.OrdinalIgnoreCase))
        {
            if (visited.Add(remaining.ModId))
            {
                sorted.Add(remaining);
            }
        }

        return sorted;
    }

    public static IReadOnlyList<ModDependencyRef> ResolveRecursiveMissingPrerequisites(
        IReadOnlyList<ModDependencyRef> rootDependencies,
        IReadOnlySet<string> alreadyInstalledIds,
        Func<string, IReadOnlyList<ModDependencyRef>> remoteCatalogLookup)
    {
        var missingOrdered = new List<ModDependencyRef>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Visit(ModDependencyRef dep)
        {
            if (!visited.Add(dep.RequiredModId))
            {
                return;
            }

            var subDeps = remoteCatalogLookup(dep.RequiredModId);
            foreach (var sub in subDeps)
            {
                Visit(sub);
            }

            if (!alreadyInstalledIds.Contains(dep.RequiredModId))
            {
                missingOrdered.Add(dep);
            }
        }

        foreach (var root in rootDependencies)
        {
            Visit(root);
        }

        return missingOrdered;
    }

    public partitionedModListView BuildPartitionedView(
        uint appId,
        IReadOnlyList<InstalledModEntry> installedMods,
        string? searchQuery = null)
    {
        if (installedMods.Any(m => m.AppId != appId))
        {
            throw new InvalidOperationException($"Cross-game mod contamination blocked! Expected only AppID {appId}.");
        }

        var aliases = LoadAliasMap(appId);
        var sorted = SortTopologically(installedMods);
        var byId = sorted.ToDictionary(m => m.ModId, StringComparer.OrdinalIgnoreCase);
        var referencedDeps = new HashSet<string>(
            sorted.SelectMany(m => m.Dependencies.Select(d => d.RequiredModId)),
            StringComparer.OrdinalIgnoreCase);

        var coreList = new List<EnrichedModViewItem>();
        var contentList = new List<EnrichedModViewItem>();
        var missingDownloadRefs = new Dictionary<string, ModDependencyRef>(StringComparer.OrdinalIgnoreCase);
        var normQuery = searchQuery?.Trim().ToLowerInvariant() ?? string.Empty;

        for (var idx = 0; idx < sorted.Count; idx++)
        {
            var mod = sorted[idx];
            aliases.TryGetValue(mod.ModId, out var alias);
            var displayName = string.IsNullOrWhiteSpace(alias) ? mod.OriginalTitle : alias;

            var missingOrDisabled = new List<string>();
            if (mod.Enabled)
            {
                foreach (var dep in mod.Dependencies)
                {
                    if (!byId.TryGetValue(dep.RequiredModId, out var installedDep))
                    {
                        missingOrDisabled.Add($"{dep.DisplayName}（未安装）");
                        missingDownloadRefs.TryAdd(dep.RequiredModId, dep);
                    }
                    else if (!installedDep.Enabled)
                    {
                        missingOrDisabled.Add($"{dep.DisplayName}（未启用）");
                    }
                }
            }

            if (!string.IsNullOrEmpty(normQuery))
            {
                var matches = displayName.ToLowerInvariant().Contains(normQuery, StringComparison.Ordinal) ||
                              mod.OriginalTitle.ToLowerInvariant().Contains(normQuery, StringComparison.Ordinal) ||
                              mod.ModId.ToLowerInvariant().Contains(normQuery, StringComparison.Ordinal);
                if (!matches)
                {
                    continue;
                }
            }

            var partition = ClassifyPartition(mod, referencedDeps);
            var viewItem = new EnrichedModViewItem(
                Mod: mod,
                EffectiveDisplayName: displayName,
                UserAliasRemark: alias,
                Partition: partition,
                HasWarningBorder: missingOrDisabled.Count > 0,
                MissingOrDisabledPrerequisiteIds: missingOrDisabled,
                LoadOrderIndex: idx);

            if (partition == ModPartitionKind.CorePrerequisiteLibrary)
            {
                coreList.Add(viewItem);
            }
            else
            {
                contentList.Add(viewItem);
            }
        }

        return new partitionedModListView(
            AppId: appId,
            CoreLibraries: coreList,
            GameplayMods: contentList,
            OneClickMissingPrerequisites: missingDownloadRefs.Values.ToList());
    }

    private string GetAliasFilePath(uint appId) =>
        Path.Combine(_gamesWorkspaceRoot, appId.ToString(), "mod_aliases.json");

    private Dictionary<string, string> LoadAliasMap(uint appId)
    {
        var path = GetAliasFilePath(appId);
        if (!File.Exists(path))
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        var raw = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path)) ?? [];
        return new Dictionary<string, string>(raw, StringComparer.OrdinalIgnoreCase);
    }

    private void SaveAliasMap(uint appId, Dictionary<string, string> map)
    {
        var path = GetAliasFilePath(appId);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(map, new JsonSerializerOptions { WriteIndented = true }));
    }
}
