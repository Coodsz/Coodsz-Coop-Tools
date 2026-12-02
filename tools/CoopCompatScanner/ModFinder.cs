using System.IO;
using BannerlordCoopLauncher.Core.Modules;
using BannerlordCoopLauncher.Core.Parsing;

namespace CoopCompatScanner;

/// <summary>Where a listed mod was found.</summary>
public enum ModSource
{
    /// <summary>The game's Modules folder.</summary>
    Modules,

    /// <summary>Steam's Workshop folder.</summary>
    Workshop,

    /// <summary>A folder chosen with Scan a folder.</summary>
    Folder,
}

/// <summary>One mod folder (the folder with SubModule.xml) the list offers for a scan.</summary>
/// <param name="Id">The module id, or the folder name when SubModule.xml can't be read.</param>
/// <param name="Name">The module name, or the folder name when SubModule.xml can't be read.</param>
/// <param name="Version">The module version, or empty.</param>
/// <param name="Folder">The mod's folder.</param>
/// <param name="Source">Where it was found.</param>
public sealed record ModEntry(string Id, string Name, string Version, string Folder, ModSource Source);

/// <summary>Lists the mods in the game's Modules folder, the Workshop folder and a folder added by hand.</summary>
public static class ModFinder
{
    /// <summary>How far under an added folder a mod is looked for, so an unzipped download with a wrapper folder is found.</summary>
    private const int AddedFolderDepth = 2;
    private const string FastModeModuleId = "FastMode";

    /// <summary>
    /// Every mod in the game's Modules folder and the Workshop folder, by name. The game's own modules and Coop are
    /// left out: they are what a mod is checked against. A mod in both places is listed twice, since the copies can differ.
    /// </summary>
    public static IReadOnlyList<ModEntry> Installed(string? gameFolder, string? workshopFolder)
    {
        var mods = new List<ModEntry>();
        if (gameFolder != null) mods.AddRange(InFolder(Path.Combine(gameFolder, "Modules"), ModSource.Modules));
        if (workshopFolder != null) mods.AddRange(InFolder(workshopFolder, ModSource.Workshop));
        return mods.Where(mod => !IsGameOrCoop(mod.Id))
            .DistinctBy(mod => FolderKey(mod.Folder), StringComparer.OrdinalIgnoreCase)
            .OrderBy(mod => mod.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(mod => mod.Source).ToList();
    }

    /// <summary>The mods right under a folder: each sub folder with a SubModule.xml. Empty when the folder can't be read.</summary>
    public static IReadOnlyList<ModEntry> InFolder(string? folder, ModSource source) =>
        SubFolders(folder).Where(HasSubModule).Select(sub => Read(sub, source)).ToList();

    /// <summary>
    /// The mods an added folder holds: the folder itself when it is a mod, else the mods up to two folders under it.
    /// A mod folder is not searched further, so a mod's own sub folders are never taken for mods.
    /// </summary>
    public static IReadOnlyList<ModEntry> InAddedFolder(string? folder)
    {
        var found = new List<ModEntry>();
        if (!string.IsNullOrWhiteSpace(folder)) Collect(folder, AddedFolderDepth, found);
        return found.OrderBy(mod => mod.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void Collect(string folder, int depth, List<ModEntry> found)
    {
        if (HasSubModule(folder))
        {
            found.Add(Read(folder, ModSource.Folder));
            return;
        }
        if (depth == 0) return;
        foreach (var sub in SubFolders(folder)) Collect(sub, depth - 1, found);
    }

    internal static bool ContainsMods(string folder)
    {
        try
        {
            return Directory.EnumerateDirectories(folder).Any(HasSubModule);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static string FolderKey(string folder) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));

    private static bool HasSubModule(string folder) => File.Exists(Path.Combine(folder, "SubModule.xml"));

    private static IReadOnlyList<string> SubFolders(string? folder)
    {
        try
        {
            return string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)
                ? Array.Empty<string>()
                : Directory.GetDirectories(folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Array.Empty<string>();
        }
    }

    /// <summary>
    /// A mod's list entry. A SubModule.xml that can't be read still gets a row under its folder name, so the scan can
    /// say what is wrong with it.
    /// </summary>
    private static ModEntry Read(string folder, ModSource source)
    {
        var manifest = ModuleManifestReader.Read(folder);
        var folderName = Path.GetFileName(folder.TrimEnd('\\', '/'));
        return manifest is null
            ? new ModEntry(folderName, folderName, string.Empty, folder, source)
            : new ModEntry(manifest.Id, manifest.Name, manifest.Version, folder, source);
    }

    private static bool IsGameOrCoop(string id) =>
        CoopJoinRules.OfficialModules.Contains(id) || BannerlordCoopModules.IsEither(id) ||
        id.Equals(FastModeModuleId, StringComparison.OrdinalIgnoreCase);
}
