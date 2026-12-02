using System.IO;
using System.Text.Json;
using BannerlordCoopLauncher.Core.IO;
using BannerlordCoopLauncher.Core.Modules;
using BannerlordCoopLauncher.Core.Parsing;
using BannerlordCoopLauncher.Core.Steam;

namespace CoopCompatScanner;

/// <summary>The three folders a scan reads. Each is null when it was not found.</summary>
/// <param name="Game">The Bannerlord folder.</param>
/// <param name="Workshop">Steam's Workshop folder for Bannerlord (workshop\content\261550).</param>
/// <param name="Coop">The Bannerlord Coop module folder.</param>
public sealed record ScannerFolders(string? Game, string? Workshop, string? Coop);

/// <summary>The folders picked with Change, kept for the next start. A null one is looked up in Steam again.</summary>
public sealed class ScannerSettings
{
    /// <summary>The picked Bannerlord folder.</summary>
    public string? GameFolder { get; set; }

    /// <summary>The picked Workshop folder.</summary>
    public string? WorkshopFolder { get; set; }

    /// <summary>The picked Coop folder.</summary>
    public string? CoopFolder { get; set; }

    /// <summary>The folder Save results last wrote to.</summary>
    public string? SaveFolder { get; set; }

    /// <summary>The folder Scan a folder last opened.</summary>
    public string? LastAddedFolder { get; set; }

    /// <summary>Where the settings are kept, next to the other Coodsz tools' settings.</summary>
    public static string DefaultPath => Path.Combine(ToolData.DefaultRoot, "CoopCompatScanner", "settings.json");

    /// <summary>The saved settings, or fresh ones when the file is missing or can't be read.</summary>
    public static ScannerSettings Load(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<ScannerSettings>(File.ReadAllText(path)) ?? new() : new();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    /// <summary>Writes the settings. False when the file can't be written; the picks then last until the window closes.</summary>
    public bool Save(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

/// <summary>
/// Finds the Bannerlord, Workshop and Coop folders the way the Coop client does (Steam's registry path, its library
/// list and app manifest, then Coop in the game's Modules folder before the Workshop copy), and checks a picked folder.
/// </summary>
public static class ScannerPathFinder
{
    /// <summary>Shown when a picked folder is not a Bannerlord Coop module.</summary>
    public const string NotCoopMessage = "This folder is not Bannerlord Coop. Pick the Coop folder that has SubModule.xml in it.";

    /// <summary>Shown when a picked folder holds no Workshop mods.</summary>
    public const string NotWorkshopMessage = "No mods found in this folder. Pick Steam's 261550 folder. It is in Steam, then steamapps, then workshop, then content.";

    private static readonly string AppId = SteamInstallFinder.BannerlordAppId.ToString();

    /// <summary>The folders for this PC: a saved pick that is still there wins, the rest come from Steam.</summary>
    public static ScannerFolders Resolve(ScannerSettings settings) =>
        Resolve(settings, SteamRegistry.TryGetSteamPath());

    /// <summary>The same with the Steam folder given, for tests.</summary>
    public static ScannerFolders Resolve(ScannerSettings settings, string? steamPath)
    {
        var files = new PhysicalFileSystem();
        var libraries = Libraries(steamPath, files);
        var game = Kept(settings.GameFolder, files) ?? OnDisk(FindGame(steamPath, files));
        var workshop = Kept(settings.WorkshopFolder, files) ?? OnDisk(FindWorkshop(game, libraries, files));
        var coop = Kept(settings.CoopFolder, files) ?? OnDisk(FindCoop(game, workshop));
        return new ScannerFolders(game, workshop, coop);
    }

    /// <summary>A found folder spelled as it is on disk, since Steam's registry path comes in lower case.</summary>
    private static string? OnDisk(string? found) => found is null ? null : PathCasing.OnDisk(found);

    private static string? Kept(string? saved, IFileSystem files) =>
        !string.IsNullOrWhiteSpace(saved) && files.DirectoryExists(saved) ? saved : null;

    /// <summary>Steam's library folders, the Steam folder itself when its list can't be read, none without Steam.</summary>
    private static IReadOnlyList<string> Libraries(string? steamPath, IFileSystem files)
    {
        if (steamPath is null) return Array.Empty<string>();
        try
        {
            var vdf = files.ReadAllText(Path.Combine(steamPath, "steamapps", "libraryfolders.vdf"));
            return vdf is null ? new[] { steamPath } : SteamInstallFinder.ReadLibraryPaths(steamPath, vdf);
        }
        catch (Exception e) when (IsSteamReadFailure(e))
        {
            return new[] { steamPath };
        }
    }

    private static string? FindGame(string? steamPath, IFileSystem files)
    {
        if (steamPath is null) return null;
        try
        {
            return SteamInstallFinder.FindGameRoot(steamPath, files);
        }
        catch (Exception e) when (IsSteamReadFailure(e))
        {
            return null;
        }
    }

    /// <summary>
    /// The Workshop folder of the library the game is in (Steam keeps a game's Workshop mods in the game's own
    /// library), else the first library that has one.
    /// </summary>
    private static string? FindWorkshop(string? game, IReadOnlyList<string> libraries, IFileSystem files)
    {
        var candidates = new List<string>();
        // <library>\steamapps\common\<game> -> <library>
        var gameLibrary = game is null ? null : Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(game.TrimEnd('\\', '/'))));
        if (!string.IsNullOrEmpty(gameLibrary)) candidates.Add(gameLibrary);
        candidates.AddRange(libraries);
        return candidates.Select(library => Path.Combine(library, "steamapps", "workshop", "content", AppId))
            .FirstOrDefault(files.DirectoryExists);
    }

    /// <summary>
    /// Coop in the game's Modules folder (the copy the game loads first), else the Workshop item. A CoopNightly counts.
    /// </summary>
    private static string? FindCoop(string? game, string? workshop)
    {
        var inModules = CoopInstall.InModules(game, nightly: true);
        if (inModules != null) return inModules.Directory;
        if (workshop is null) return null;
        var item = Path.Combine(workshop, CoopInstall.WorkshopId);
        return CoopInstall.Read(item, inModules: false, nightly: true)?.Directory;
    }

    private static bool IsSteamReadFailure(Exception e) =>
        e is IOException or UnauthorizedAccessException or FormatException or VdfException;

    /// <summary>The Bannerlord folder a pick points at (the folder itself or one above it), or null.</summary>
    public static string? CheckGame(string? picked) => GameRoot.Normalize(picked, new PhysicalFileSystem());

    /// <summary>
    /// The Workshop folder a pick points at: the pick itself when it holds mods, else the 261550 folder under a picked
    /// Steam, steamapps, workshop or content folder. Null when neither holds a mod.
    /// </summary>
    public static string? CheckWorkshop(string? picked, string? game = null)
    {
        if (string.IsNullOrWhiteSpace(picked)) return null;
        var candidates = new[]
        {
            picked,
            Path.Combine(picked, AppId),
            Path.Combine(picked, "content", AppId),
            Path.Combine(picked, "workshop", "content", AppId),
            Path.Combine(picked, "steamapps", "workshop", "content", AppId),
        };
        return candidates.FirstOrDefault(folder => !IsInGame(folder, game) && ModFinder.ContainsMods(folder));
    }

    private static bool IsInGame(string folder, string? game)
    {
        if (game is null) return false;
        var relative = Path.GetRelativePath(game, folder);
        return !Path.IsPathRooted(relative) && relative != ".." &&
               !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    /// <summary>The Coop module folder a pick points at, or null when it holds no Coop.</summary>
    public static string? CheckCoop(string? picked) =>
        string.IsNullOrWhiteSpace(picked) ? null : CoopInstall.Read(picked, inModules: false, nightly: true)?.Directory;
}
