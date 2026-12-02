using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using CoopCompatScan;

namespace CoopCompatScanner;

/// <summary>One signal as the details panel shows it.</summary>
/// <param name="Title">What was found, in plain words.</param>
/// <param name="Weight">The category this signal points to, that it needs a manual review, or that it is only a note.</param>
/// <param name="Kind">The scanner's own name for it.</param>
/// <param name="Location">The mod method, type or file it was found in.</param>
/// <param name="Detail">The game or Coop member involved, or a short note.</param>
/// <param name="Path">For a change reached from a screen: the chain of mod methods that leads to it, or null.</param>
public sealed record SignalLine(string Title, string Weight, string Kind, string Location, string Detail, string? Path);

/// <summary>One row of the results table, with everything the details panel shows for it.</summary>
public sealed class ResultRow
{
    /// <summary>A row for a mod's outcome.</summary>
    public ResultRow(ModOutcome outcome)
    {
        Mod = outcome.Mod;
        Report = outcome.Report;
        Error = outcome.Error;
        var report = outcome.Report;
        Name = Pick(report?.ModuleName, outcome.Mod.Name);
        Version = Pick(report?.ModuleVersion, outcome.Mod.Version);
        Verdict = report is null ? ScanVerdict.CouldNotRead : VerdictRules.Of(report);
        NeedsReview = report != null && VerdictRules.HasReviewFlag(report);
        MainReason = report is null ? outcome.Error ?? string.Empty : VerdictRules.MainReason(report);
        Signals = report is null
            ? Array.Empty<SignalLine>()
            : report.Signals.OrderBy(SignalOrder).ThenByDescending(signal => signal.Category).Select(ToLine).ToList();
    }

    private static string Pick(string? first, string second) => string.IsNullOrWhiteSpace(first) ? second : first;

    private enum SignalGroup { PatchWork, ManualReview, Settings, Note }

    private static SignalGroup SignalOrder(Signal signal)
    {
        if (signal.Category >= Category.ThinAdapter) return SignalGroup.PatchWork;
        if (signal.Unresolved) return SignalGroup.ManualReview;
        return signal.Category == Category.SettingsSyncOnly ? SignalGroup.Settings : SignalGroup.Note;
    }

    private static SignalLine ToLine(Signal signal) => new(SignalText.Title(signal.Kind), SignalText.Weight(signal),
        signal.Kind.ToString(), signal.Location, signal.Detail, signal.Path is { Count: > 0 } path ? string.Join(" > ", path) : null);

    /// <summary>The mod this row is for.</summary>
    public ModEntry Mod { get; }

    /// <summary>The scanner's report, or null when the mod could not be read.</summary>
    public ScanReport? Report { get; }

    /// <summary>Why there is no report, or null.</summary>
    public string? Error { get; }

    /// <summary>The mod's name.</summary>
    public string Name { get; }

    /// <summary>The mod's version, or empty.</summary>
    public string Version { get; }

    /// <summary>The scanner's verdict, or that the mod could not be read.</summary>
    public ScanVerdict Verdict { get; }

    /// <summary>The verdict in words.</summary>
    public string VerdictText => VerdictRules.Label(Verdict);

    /// <summary>What the verdict means, in one line.</summary>
    public string Meaning => VerdictRules.Meaning(Verdict);

    /// <summary>True when a Thin adapter, Real work or Blocked mod also has code the scan could not follow.</summary>
    public bool NeedsReview { get; }

    /// <summary>The tag shown next to the verdict of such a mod, or empty.</summary>
    public string ReviewTag => NeedsReview ? VerdictRules.ManualReviewTag : string.Empty;

    /// <summary>What the manual review flag means, or empty without the flag.</summary>
    public string ReviewMeaning => NeedsReview ? VerdictRules.ManualReviewMeaning : string.Empty;

    /// <summary>The verdict with its flag in one line, such as "Thin adapter, manual review".</summary>
    public string VerdictLine => NeedsReview ? VerdictText + ", " + VerdictRules.ManualReviewTag : VerdictText;

    /// <summary>The main reason for the verdict, or the read error.</summary>
    public string MainReason { get; }

    /// <summary>Every signal, the ones in the highest category first.</summary>
    public IReadOnlyList<SignalLine> Signals { get; }

    /// <summary>True when the scanner found nothing at all to list.</summary>
    public bool HasNoSignals => Signals.Count == 0;

    /// <summary>The DLLs that were read and the shared libraries that were skipped, in one line each.</summary>
    public string FilesText
    {
        get
        {
            if (Report is null) return string.Empty;
            var read = Report.Files.Count == 0 ? "No DLL of its own" : "Read " + string.Join(", ", Report.Files.Select(file => file.Name));
            return Report.SkippedFiles.Count == 0 ? read : read + ". Skipped shared libraries " + string.Join(", ", Report.SkippedFiles);
        }
    }

    /// <summary>Where a mod was found, in words.</summary>
    public string SourceText => SourceLabel(Mod.Source);

    /// <summary>The words for a mod's source.</summary>
    public static string SourceLabel(ModSource source) => source switch
    {
        ModSource.Modules => "Modules folder",
        ModSource.Workshop => "Workshop",
        _ => "Added folder",
    };

    /// <summary>Orders results by verdict severity and then by mod name.</summary>
    internal static IComparer<ResultRow> Order { get; } = Comparer<ResultRow>.Create((left, right) =>
    {
        var severity = Rank(left.Verdict).CompareTo(Rank(right.Verdict));
        return severity != 0 ? severity : StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name);
    });

    private static int Rank(ScanVerdict verdict)
    {
        var rank = VerdictRules.WorstFirst.IndexOf(verdict);
        return rank >= 0 ? rank : throw new ArgumentOutOfRangeException(nameof(verdict));
    }
}

/// <summary>What a finished run was checked against, for the summary.</summary>
/// <param name="When">When the run finished.</param>
/// <param name="GameFolder">The Bannerlord folder, or null.</param>
/// <param name="CoopFolder">The Coop folder, or null.</param>
/// <param name="CoopVersion">Coop's version, or empty when Coop was not read.</param>
/// <param name="CoopProblem">What could not be checked in Coop, or null.</param>
public sealed record RunInfo(DateTime When, string? GameFolder, string? CoopFolder, string CoopVersion, string? CoopProblem, string? GameProblem = null);

/// <summary>The results as text to paste and as files to keep.</summary>
public static class ScanExport
{
    private static IReadOnlyList<ScanVerdict> Order => VerdictRules.WorstFirst;

    /// <summary>
    /// The counts in one line, such as "3 mods scanned. 1 Real work, 2 Works as is. 1 with a manual review flag."
    /// </summary>
    public static string Counts(IReadOnlyCollection<ResultRow> rows)
    {
        var mods = rows.Count == 1 ? "1 mod scanned." : rows.Count + " mods scanned.";
        if (rows.Count == 0) return mods;
        var parts = Order.Select(verdict => (verdict, count: rows.Count(row => row.Verdict == verdict)))
            .Where(part => part.count > 0).Select(part => part.count + " " + VerdictRules.Label(part.verdict));
        var flagged = rows.Count(row => row.NeedsReview);
        return mods + " " + string.Join(", ", parts) + "." + (flagged > 0 ? $" {flagged} with a manual review flag." : string.Empty);
    }

    /// <summary>The summary Copy summary puts on the clipboard: what was checked against, the counts and one line per mod.</summary>
    public static string Summary(IReadOnlyCollection<ResultRow> rows, RunInfo run)
    {
        var text = new StringBuilder();
        AppendHeader(text, rows, run);
        foreach (var verdict in Order)
        {
            var group = rows.Where(row => row.Verdict == verdict).OrderBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ToList();
            if (group.Count == 0) continue;
            text.AppendLine().AppendLine(VerdictRules.Label(verdict));
            foreach (var row in group) text.AppendLine("  " + ModLine(row));
        }
        return text.ToString();
    }

    /// <summary>The text file: the summary, then every mod with all its signals.</summary>
    public static string FullText(IReadOnlyCollection<ResultRow> rows, RunInfo run)
    {
        var text = new StringBuilder(Summary(rows, run));
        text.AppendLine().AppendLine("Details");
        foreach (var row in rows.OrderBy(row => row, ResultRow.Order))
        {
            text.AppendLine().AppendLine(ModLine(row));
            text.AppendLine("  Verdict: " + row.VerdictLine + ". " + row.Meaning);
            text.AppendLine("  Folder: " + row.Mod.Folder);
            if (row.FilesText.Length > 0) text.AppendLine("  Files: " + row.FilesText);
            foreach (var signal in row.Signals)
            {
                text.AppendLine($"  [{signal.Weight}] {signal.Title} ({signal.Kind})");
                text.AppendLine("      In: " + signal.Location);
                text.AppendLine("      What: " + signal.Detail);
                if (signal.Path != null) text.AppendLine("      Reached through: " + signal.Path);
            }
        }
        return text.ToString();
    }

    private static void AppendHeader(StringBuilder text, IReadOnlyCollection<ResultRow> rows, RunInfo run)
    {
        text.AppendLine("Coop Compat Scanner, " + run.When.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
        text.AppendLine("Bannerlord: " + (run.GameFolder ?? "not found, so game code was not followed"));
        if (run.CoopVersion.Length > 0 || run.CoopProblem is null)
            text.AppendLine($"Coop: {(run.CoopVersion.Length > 0 ? run.CoopVersion : "unknown version")} in {run.CoopFolder}");
        if (run.CoopProblem != null) text.AppendLine(run.CoopProblem);
        if (run.GameProblem != null) text.AppendLine(run.GameProblem);
        text.AppendLine(Counts(rows));
    }

    private static string ModLine(ResultRow row) =>
        (row.Version.Length > 0 ? row.Name + " " + row.Version : row.Name) +
        (row.NeedsReview ? " (" + VerdictRules.ManualReviewTag + ")" : string.Empty) + ": " + row.MainReason;

    /// <summary>The JSON file: the run, then every mod with the scanner's full report, as CoopCompatScan --out writes it.</summary>
    public static string Json(IReadOnlyCollection<ResultRow> rows, RunInfo run)
    {
        var mods = rows.OrderBy(row => row, ResultRow.Order)
            .Select(row => new ExportMod(row.Name, row.Mod.Id, row.Version, row.SourceText, row.Mod.Folder, row.VerdictText,
                row.NeedsReview, row.MainReason, row.Error, row.Report)).ToList();
        var file = new ExportFile(run.When.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), run.GameFolder, run.CoopFolder, run.CoopVersion,
            run.CoopProblem, run.GameProblem, mods);
        return JsonSerializer.Serialize(file, CoopCompatScan.Program.Json);
    }

    /// <summary>
    /// Writes the JSON and the text file into a folder, named by the time of the run so an earlier save is kept.
    /// Returns the two paths.
    /// </summary>
    public static (string Json, string Text) Save(string folder, IReadOnlyCollection<ResultRow> rows, RunInfo run)
    {
        Directory.CreateDirectory(folder);
        var name = "coop-compat-scan " + run.When.ToString("yyyy-MM-dd HHmmss", CultureInfo.InvariantCulture);
        var stem = Path.Combine(folder, name);
        var candidate = stem;
        for (var suffix = 2; Path.Exists(candidate + ".json") || Path.Exists(candidate + ".txt"); suffix++)
            candidate = $"{stem} ({suffix})";

        var json = candidate + ".json";
        var text = candidate + ".txt";
        var staging = Path.Combine(folder, "." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        var stagedJson = Path.Combine(staging, "report.json");
        var stagedText = Path.Combine(staging, "report.txt");
        var publishedJson = false;
        try
        {
            File.WriteAllText(stagedJson, Json(rows, run));
            File.WriteAllText(stagedText, FullText(rows, run));
            File.Move(stagedJson, json);
            publishedJson = true;
            File.Move(stagedText, text);
            return (json, text);
        }
        catch
        {
            if (publishedJson) File.Delete(json);
            throw;
        }
        finally
        {
            File.Delete(stagedJson);
            File.Delete(stagedText);
            Directory.Delete(staging);
        }
    }

    private sealed record ExportFile(string ScannedAt, string? GameFolder, string? CoopFolder, string CoopVersion,
        string? CoopProblem, string? GameProblem, IReadOnlyList<ExportMod> Mods);

    private sealed record ExportMod(string Name, string Id, string Version, string Source, string Folder, string Verdict,
        bool ManualReview, string MainReason, string? Error, ScanReport? Report);
}
