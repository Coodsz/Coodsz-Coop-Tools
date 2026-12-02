using System.IO;
using CoopCompatScan;

namespace CoopCompatScanner;

/// <summary>What every mod of one run is checked against.</summary>
/// <param name="Coop">Coop's patched methods, or the empty catalogue when Coop was not read.</param>
/// <param name="GameBins">The game's bin folders, empty without a game folder.</param>
/// <param name="CoopProblem">What could not be checked in Coop, or null when coverage is complete.</param>
/// <param name="GameProblem">Why the game bins could not be checked, or null.</param>
public sealed record ScanContext(CoopCatalogue Coop, IReadOnlyList<string> GameBins, string? CoopProblem, string? GameProblem = null);

/// <summary>One mod's outcome: its report, or why there is none.</summary>
/// <param name="Mod">The mod that was scanned.</param>
/// <param name="Report">The scanner's report, or null when the mod could not be read.</param>
/// <param name="Error">Why there is no report, or null.</param>
public sealed record ModOutcome(ModEntry Mod, ScanReport? Report, string? Error);

/// <summary>The scan itself, behind an interface so the window's logic can be tested without real mods.</summary>
public interface IScanEngine
{
    /// <summary>Reads Coop and the game's folders once for a run. A Coop that can't be read is a problem line, not an error.</summary>
    ScanContext Prepare(string? coopFolder, string? gameFolder);

    /// <summary>Scans one mod. A mod that can't be read comes back with an error, never as an exception.</summary>
    ModOutcome Scan(ModEntry mod, ScanContext context);
}

/// <summary>Runs the scan in this process with the CoopCompatScan project's own code. It only reads files.</summary>
public sealed class ScanEngine : IScanEngine
{
    /// <summary>Shown when no Coop folder is set.</summary>
    public const string NoCoopProblem = "Bannerlord Coop was not found, so clashes with Coop's own patches were not checked.";

    /// <inheritdoc />
    public ScanContext Prepare(string? coopFolder, string? gameFolder)
    {
        var (bins, gameProblem) = Bins(gameFolder);
        if (string.IsNullOrWhiteSpace(coopFolder)) return new ScanContext(CoopCatalogue.None, bins, NoCoopProblem, gameProblem);
        try
        {
            var coop = CoopCatalogue.FromModule(coopFolder, bins);
            return new ScanContext(coop, bins, CoverageProblem(coop), gameProblem);
        }
        catch (Exception e) when (ModScanner.IsReadFailure(e))
        {
            return new ScanContext(CoopCatalogue.None, bins,
                "Bannerlord Coop could not be read, so clashes with Coop's own patches were not checked. " + e.Message, gameProblem);
        }
    }

    private static string? CoverageProblem(CoopCatalogue coop)
    {
        var problems = new List<string>();
        if (coop.UnresolvedPatches > 0 || coop.UnreadableBodies > 0)
            problems.Add($"The scanner could not read {coop.UnresolvedPatches} patch targets and {coop.UnreadableBodies} method bodies.");
        if (coop.MissingDeclaredAssemblies.Count > 0)
            problems.Add(CoopCatalogue.MissingFilesDetail(coop.MissingDeclaredAssemblies).TrimStart());
        return problems.Count == 0 ? null : "Coop patch coverage is incomplete. " + string.Join(" ", problems);
    }

    private static (IReadOnlyList<string> Bins, string? Problem) Bins(string? gameFolder)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(gameFolder)) return (Array.Empty<string>(), null);
            var bins = ModScanner.GameBinFolders(gameFolder);
            return Directory.Exists(ModScanner.ClientBinOf(gameFolder))
                ? (bins, null)
                : (bins, "Bannerlord's game bin folder was not found, so its code could not be fully checked.");
        }
        catch (Exception e) when (ModScanner.IsReadFailure(e))
        {
            return (Array.Empty<string>(), "Bannerlord game folders could not be read. " + e.Message);
        }
    }

    /// <inheritdoc />
    public ModOutcome Scan(ModEntry mod, ScanContext context)
    {
        try
        {
            return new ModOutcome(mod, ModScanner.ScanModule(mod.Folder, context.Coop, context.GameBins), null);
        }
        catch (Exception e) when (ModScanner.IsReadFailure(e))
        {
            return new ModOutcome(mod, null, e.Message);
        }
        // One mod the scanner trips over must not end the whole run, so anything else is that mod's error too.
        catch (Exception e)
        {
            return new ModOutcome(mod, null, $"The scanner stopped on this mod ({e.GetType().Name}). {e.Message}");
        }
    }
}
