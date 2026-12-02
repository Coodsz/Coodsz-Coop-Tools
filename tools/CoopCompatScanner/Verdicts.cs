using CoopCompatScan;

namespace CoopCompatScanner;

/// <summary>
/// What a results row says: one of the scanner's six verdicts (README.md, Categories), or that the mod's folder could
/// not be read at all, which is an error and not a verdict.
/// </summary>
public enum ScanVerdict
{
    /// <summary>Install on the server and every player.</summary>
    WorksAsIs,

    /// <summary>Works when every PC uses the host's MCM settings.</summary>
    SettingsSyncOnly,

    /// <summary>The logic is fine but runs in the wrong place.</summary>
    ThinAdapter,

    /// <summary>Needs new sync.</summary>
    RealWork,

    /// <summary>Clashes with how Coop works.</summary>
    Blocked,

    /// <summary>The scan could not follow some code in a mod it would otherwise call safe.</summary>
    Unresolved,

    /// <summary>No report: the mod's folder or SubModule.xml could not be read.</summary>
    CouldNotRead,
}

/// <summary>
/// The scanner's verdict for a report, its label and one line meaning, and the signal behind it. The verdict is the
/// scanner's own (<see cref="ScanReport.Verdict"/>); nothing here regroups or renames its categories.
/// </summary>
public static class VerdictRules
{
    /// <summary>The main reason of a mod with no finding at all.</summary>
    public const string NothingFound = "Nothing found that Coop has to sync";

    /// <summary>The tag next to a Thin adapter, Real work or Blocked verdict whose mod also has code the scan could not follow.</summary>
    public const string ManualReviewTag = "manual review";

    /// <summary>What the manual review flag means, for the details panel.</summary>
    public const string ManualReviewMeaning =
        "Manual review. The scan could not follow some of this mod's code, so the real category may be higher. Check the parts marked Manual review below by hand.";

    /// <summary>The words the table shows for a verdict.</summary>
    public static string Label(ScanVerdict verdict) => verdict switch
    {
        ScanVerdict.WorksAsIs => "Works as is",
        ScanVerdict.SettingsSyncOnly => "Settings sync only",
        ScanVerdict.ThinAdapter => "Thin adapter",
        ScanVerdict.RealWork => "Real work",
        ScanVerdict.Blocked => "Blocked",
        ScanVerdict.Unresolved => "Unresolved (manual review)",
        ScanVerdict.CouldNotRead => "Couldn't read",
        _ => throw new ArgumentOutOfRangeException(nameof(verdict)),
    };

    /// <summary>The words for one of the scanner's categories.</summary>
    public static string Label(Category category) => Label(Of(category));

    /// <summary>What a verdict means in one line, as the scanner's README says it.</summary>
    public static string Meaning(ScanVerdict verdict) => verdict switch
    {
        ScanVerdict.WorksAsIs => "Install on the server and every player.",
        ScanVerdict.SettingsSyncOnly => "Works when every PC uses the host's MCM settings.",
        ScanVerdict.ThinAdapter => "The logic is fine but runs in the wrong place.",
        ScanVerdict.RealWork => "Needs new sync.",
        ScanVerdict.Blocked => "Clashes with how Coop works.",
        ScanVerdict.Unresolved => "The scan could not follow some code in a mod it would otherwise call Works as is or Settings sync only.",
        ScanVerdict.CouldNotRead => "The mod's files could not be read, so there is no verdict.",
        _ => throw new ArgumentOutOfRangeException(nameof(verdict)),
    };

    /// <summary>
    /// The scanner's verdict for a report: Unresolved when the scanner says so (code it could not follow in a mod it
    /// would otherwise call Works as is or Settings sync only), else the report's category.
    /// </summary>
    public static ScanVerdict Of(ScanReport report) =>
        report.IsUnresolved ? ScanVerdict.Unresolved : Of(report.Category);

    private static ScanVerdict Of(Category category) => category switch
    {
        Category.WorksAsIs => ScanVerdict.WorksAsIs,
        Category.SettingsSyncOnly => ScanVerdict.SettingsSyncOnly,
        Category.ThinAdapter => ScanVerdict.ThinAdapter,
        Category.RealWork => ScanVerdict.RealWork,
        Category.Blocked => ScanVerdict.Blocked,
        _ => throw new ArgumentOutOfRangeException(nameof(category)),
    };

    /// <summary>
    /// True when a higher category (Thin adapter, Real work, Blocked) also has code the scan could not follow. The
    /// category stays as it is and the flag shows next to it. An Unresolved verdict says the same in its own name.
    /// </summary>
    public static bool HasReviewFlag(ScanReport report) => report.NeedsManualReview && Of(report) != ScanVerdict.Unresolved;

    /// <summary>
    /// The signal behind the verdict: for an Unresolved mod the first thing that could not be read or followed (an
    /// unreadable or missing DLL first), else the first signal in the report's own category. Null when nothing was found.
    /// </summary>
    public static Signal? MainSignal(ScanReport report)
    {
        if (Of(report) == ScanVerdict.Unresolved)
        {
            return report.Signals.Where(signal => signal.Unresolved)
                .OrderByDescending(signal => signal.Kind is SignalKind.MissingAssembly or SignalKind.UnreadableAssembly)
                .FirstOrDefault();
        }
        return report.Signals.FirstOrDefault(signal => signal.Category == report.Category)
            ?? report.Signals.FirstOrDefault(signal => signal.Kind == SignalKind.NoCode);
    }

    /// <summary>The main reason in plain words.</summary>
    public static string MainReason(ScanReport report) =>
        MainSignal(report) is { } signal ? SignalText.Title(signal.Kind) : NothingFound;

    /// <summary>Worst first, so the mods that need the most work are at the top of the table and the summary.</summary>
    public static readonly System.Collections.ObjectModel.ReadOnlyCollection<ScanVerdict> WorstFirst = Array.AsReadOnly(new[]
    {
        ScanVerdict.Blocked, ScanVerdict.RealWork, ScanVerdict.ThinAdapter, ScanVerdict.Unresolved, ScanVerdict.CouldNotRead,
        ScanVerdict.SettingsSyncOnly, ScanVerdict.WorksAsIs,
    });
}

/// <summary>Each scanner signal in plain words, for the table and the details panel.</summary>
public static class SignalText
{
    /// <summary>What a signal kind means, as a short line without a full stop.</summary>
    public static string Title(SignalKind kind) => kind switch
    {
        SignalKind.UiType => "Has its own screens",
        SignalKind.UiHarmonyTarget => "Patches a screen or menu",
        SignalKind.LifecycleHarmonyTarget => "Patches a start up or loading method",
        SignalKind.CampaignBehavior => "Adds a campaign behavior",
        SignalKind.ModelOverride => "Replaces a game model",
        SignalKind.MissionBehavior => "Adds a battle behavior",
        SignalKind.NoCode => "No code of its own, only data and assets",
        SignalKind.SystemInterop => "Calls Windows directly",
        SignalKind.DefinitionRegistration => "Registers skills, perks or traits at start up",
        SignalKind.McmSettings => "Has MCM settings, so every PC needs the host's settings",
        SignalKind.ConfigFile => "Reads its own config file, which can differ between PCs",
        SignalKind.SavedState => "Keeps its own data in the save",
        SignalKind.StateCall => "Changes campaign state",
        SignalKind.MissionStateCall => "Changes battle state",
        SignalKind.FieldWrite => "Writes a game field directly",
        SignalKind.ClientInitiatedWrite => "Changes the game from a button, menu, dialog or hotkey",
        SignalKind.MainHeroUse => "Uses the main hero in logic the server runs",
        SignalKind.ModelCache => "Keeps a cache inside a game model",
        SignalKind.StateHarmonyTarget => "Patches a campaign method",
        SignalKind.MissionHarmonyTarget => "Patches a battle method",
        SignalKind.CoopPatchOrder => "Patches a method Coop also patches, or Coop itself",
        SignalKind.TimeControl => "Changes the game speed or pause",
        SignalKind.SaveSystemObserver => "Patches the save system without replacing it",
        SignalKind.ExternalProcess => "Starts another program",
        SignalKind.RuntimeObject => "Makes new heroes, clans, parties, settlements or items while the game runs",
        SignalKind.CustomPartyComponent => "Adds its own kind of party",
        SignalKind.CustomDecision => "Adds its own kingdom decision",
        SignalKind.AgentWrite => "Changes troops in a battle directly",
        SignalKind.OwnThread => "Runs its own thread",
        SignalKind.Native => "Ships a native DLL, which can't be checked",
        SignalKind.CoopPatchConflict => "Can skip a method Coop patches, so Coop's sync may not run",
        SignalKind.SaveSystemPatch => "Can replace part of the save system",
        SignalKind.UnfollowableCode => "Has code the scan could not follow",
        SignalKind.DynamicPatch => "Applies patches the scan could not read",
        SignalKind.MissingAssembly => "A DLL named in SubModule.xml is missing",
        SignalKind.UnreadableAssembly => "A DLL could not be read",
        _ => kind.ToString(),
    };

    /// <summary>What a signal counts for, for the details panel: the category it points to, a manual review, or a note.</summary>
    public static string Weight(Signal signal) =>
        signal.Unresolved ? "Manual review"
        : signal.Category is { } category ? VerdictRules.Label(category)
        : "Note";
}
