using System.Text.Json;
using System.Text.Json.Serialization;

namespace CoopCompatScan;

/// <summary>
/// A mod whose Coop status we already know, with the range its category must fall in. "AtLeast" is the hard check
/// (a mod known to need work must never come out safe). "AtMost" is soft: landing higher only costs a human look.
/// </summary>
public sealed record KnownMod(string Id, Category? AtLeast, Category? AtMost, string Source);

/// <summary>How one known mod's verdict compares with what we know.</summary>
public enum CalibrationOutcome
{
    /// <summary>In range.</summary>
    Pass,

    /// <summary>A known working mod landed higher than its AtMost (soft).</summary>
    Over,

    /// <summary>A known working mod was in range but had code the scan couldn't follow: neither a pass nor a fail.</summary>
    Review,

    /// <summary>A mod known to need work came out safer than that (hard).</summary>
    Fail,

    /// <summary>Not found under the mod folders.</summary>
    Missing,

    /// <summary>Found, but its files could not be read.</summary>
    Error,
}

/// <summary>The result of scanning one known mod.</summary>
public sealed record CalibrationRow(KnownMod Mod, ScanReport? Report, CalibrationOutcome Outcome, string Note);

/// <summary>Runs the scan on the known mods and checks each verdict against what we know.</summary>
public static class Calibration
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Reads the known mod list.</summary>
    public static IReadOnlyList<KnownMod> Load(string path)
    {
        List<KnownMod>? mods;
        try
        {
            mods = JsonSerializer.Deserialize<KnownModFile>(File.ReadAllText(path), Options)?.Mods;
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"{path} is not valid JSON: {e.Message}", e);
        }
        if (mods is null) throw new InvalidDataException($"No mods in {path}");
        // An entry with no bound, or both, would always grade as a pass, so the file is refused instead.
        foreach (var mod in mods)
        {
            if (mod is null || string.IsNullOrWhiteSpace(mod.Id)) throw new InvalidDataException($"An entry in {path} has no id");
            var hasOneBound = mod.AtLeast.HasValue ^ mod.AtMost.HasValue;
            if (!hasOneBound) throw new InvalidDataException($"{mod.Id} in {path} needs exactly one of atLeast or atMost");
            if (string.IsNullOrWhiteSpace(mod.Source)) throw new InvalidDataException($"{mod.Id} in {path} needs a source");
        }
        return mods;
    }

    /// <summary>
    /// Finds each known mod by its SubModule.xml id under the given folders, scans it and grades the verdict. Problems
    /// finding mods (a broken SubModule.xml, the same id twice) go to <paramref name="warn"/>.
    /// </summary>
    public static List<CalibrationRow> Run(IReadOnlyList<KnownMod> mods, IEnumerable<string> modRoots, CoopCatalogue coop,
        IReadOnlyList<string> gameBinFolders, Action<string> warn) =>
        Run(mods, modRoots, folder => ModScanner.ScanModule(folder, coop, gameBinFolders), warn);

    /// <summary>The same run with the scan passed in, so tests can make a scan fail.</summary>
    internal static List<CalibrationRow> Run(IReadOnlyList<KnownMod> mods, IEnumerable<string> modRoots,
        Func<string, ScanReport> scan, Action<string> warn)
    {
        var installed = FindModules(modRoots, warn);
        var rows = new List<CalibrationRow>();
        foreach (var mod in mods)
        {
            if (!installed.TryGetValue(mod.Id, out var folder))
            {
                rows.Add(new CalibrationRow(mod, null, CalibrationOutcome.Missing, "not found under the mod folders"));
                continue;
            }
            try
            {
                rows.Add(Grade(mod, scan(folder)));
            }
            catch (Exception e) when (ModScanner.IsReadFailure(e))
            {
                // One broken mod must not stop the whole run.
                rows.Add(new CalibrationRow(mod, null, CalibrationOutcome.Error, e.Message));
            }
        }
        return rows;
    }

    /// <summary>
    /// True for a verdict that was checked against its bound (Pass, Over or Fail); Review, Missing and Error rows prove
    /// nothing.
    /// </summary>
    private static bool IsGraded(CalibrationRow row) =>
        row.Outcome is CalibrationOutcome.Pass or CalibrationOutcome.Over or CalibrationOutcome.Fail;

    /// <summary>
    /// Why the run failed, or null when it passed: a mod known to need work came out safer, one of those couldn't be read
    /// (its bound went unchecked), or no mod got a checked verdict at all.
    /// </summary>
    public static string? FailureReason(IReadOnlyList<CalibrationRow> rows)
    {
        if (rows.FirstOrDefault(r => r.Outcome == CalibrationOutcome.Fail) is { } fail)
            return $"{fail.Mod.Id} is known to need work but came out safer: {fail.Note}";
        if (rows.FirstOrDefault(r => r.Outcome == CalibrationOutcome.Error && r.Mod.AtLeast != null) is { } unread)
            return $"{unread.Mod.Id} is known to need work but couldn't be read, so its bound went unchecked.";
        if (!rows.Any(IsGraded))
            return "No known mod got a checked verdict from the --mods folders.";
        return null;
    }

    /// <summary>Grades one verdict against the known range.</summary>
    public static CalibrationRow Grade(KnownMod mod, ScanReport report)
    {
        if (mod.AtLeast is { } least && report.Category < least)
            return new CalibrationRow(mod, report, CalibrationOutcome.Fail, $"scan said {report.Verdict}, known to need at least {least}");
        if (mod.AtMost is { } most && report.Category > most)
            return new CalibrationRow(mod, report, CalibrationOutcome.Over, $"scan said {report.Verdict}, known to work at {most} or below");
        // In range but with code the scan couldn't follow: the upper bound isn't proven, so it needs a look.
        if (mod.AtMost != null && report.NeedsManualReview)
            return new CalibrationRow(mod, report, CalibrationOutcome.Review, $"scan said {report.Verdict} but could not follow some code");
        return new CalibrationRow(mod, report, CalibrationOutcome.Pass, $"scan said {report.Verdict}");
    }

    /// <summary>Module id to folder for every SubModule.xml one level under each root. The first root wins on a clash.</summary>
    internal static Dictionary<string, string> FindModules(IEnumerable<string> roots, Action<string> warn)
    {
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var folders = roots.Where(Directory.Exists).SelectMany(Directory.GetDirectories);
        foreach (var folder in folders)
        {
            var subModule = Path.Combine(folder, "SubModule.xml");
            if (!File.Exists(subModule)) continue;
            string? id;
            try
            {
                id = SubModuleXml.Read(subModule).Id;
            }
            catch (Exception e) when (ModScanner.IsReadFailure(e))
            {
                warn($"SubModule.xml unreadable, skipped: {subModule} ({e.Message})");
                continue;
            }
            if (string.IsNullOrEmpty(id)) continue;
            if (!found.TryAdd(id, folder))
                warn($"{id} is in two places, using {found[id]} and not {folder}");
        }
        return found;
    }

    private sealed record KnownModFile(List<KnownMod> Mods);
}
