namespace CoopCompatScan;

/// <summary>
/// The compatibility buckets, lowest risk first. A mod lands in the highest bucket any of its signals points to.
/// </summary>
public enum Category
{
    /// <summary>Install on the server and every player, nothing else.</summary>
    WorksAsIs = 1,

    /// <summary>Works when every PC uses the host's MCM settings.</summary>
    SettingsSyncOnly = 2,

    /// <summary>The logic is fine but runs in the wrong place, so a small adapter routes it.</summary>
    ThinAdapter = 3,

    /// <summary>Needs new sync: runtime objects, custom decisions, agent writes, threads, native code.</summary>
    RealWork = 4,

    /// <summary>Clashes with how Coop works (for example it patches the save system).</summary>
    Blocked = 5,
}

/// <summary>
/// One thing the scan found. Each kind has a fixed category, or none when it is only context.
/// </summary>
public enum SignalKind
{
    // Context only (no category of their own).
    UiType,
    UiHarmonyTarget,
    LifecycleHarmonyTarget,
    CampaignBehavior,
    ModelOverride,
    MissionBehavior,
    NoCode,
    SystemInterop,
    DefinitionRegistration,

    // Settings sync.
    McmSettings,

    // Thin adapter.
    ConfigFile,
    SavedState,
    StateCall,
    MissionStateCall,
    FieldWrite,
    ClientInitiatedWrite,
    MainHeroUse,
    ModelCache,
    StateHarmonyTarget,
    MissionHarmonyTarget,
    CoopPatchOrder,
    TimeControl,
    SaveSystemObserver,
    ExternalProcess,

    // Real work.
    RuntimeObject,
    CustomPartyComponent,
    CustomDecision,
    AgentWrite,
    OwnThread,
    Native,
    CoopPatchConflict,

    // Blocked.
    SaveSystemPatch,

    // The scan could not follow it, so a human looks.
    UnfollowableCode,
    DynamicPatch,
    MissingAssembly,
    UnreadableAssembly,
}

/// <summary>A signal with where it was found and why it matters.</summary>
/// <param name="Kind">What was found.</param>
/// <param name="Location">The mod method or type it was found in, as Type::Method.</param>
/// <param name="Detail">The game or Coop member involved, or a short note.</param>
/// <param name="Path">For a write reached from a UI callback: the chain of mod methods from the callback to the write.</param>
public sealed record Signal(SignalKind Kind, string Location, string Detail, IReadOnlyList<string>? Path = null)
{
    /// <summary>The category this signal pushes the mod into, or null for context only.</summary>
    public Category? Category => CategoryOf(Kind);

    /// <summary>True when the scan could not follow the code, so the verdict can never be "safe".</summary>
    public bool Unresolved =>
        Kind is SignalKind.UnfollowableCode or SignalKind.DynamicPatch or SignalKind.MissingAssembly or SignalKind.UnreadableAssembly;

    /// <summary>The fixed category of each signal kind.</summary>
    public static Category? CategoryOf(SignalKind kind) => kind switch
    {
        SignalKind.McmSettings => CoopCompatScan.Category.SettingsSyncOnly,
        SignalKind.ConfigFile or SignalKind.SavedState or SignalKind.StateCall or SignalKind.MissionStateCall or SignalKind.FieldWrite or
            SignalKind.ClientInitiatedWrite or SignalKind.MainHeroUse or SignalKind.ModelCache or
            SignalKind.StateHarmonyTarget or SignalKind.MissionHarmonyTarget or SignalKind.CoopPatchOrder or
            SignalKind.TimeControl or SignalKind.SaveSystemObserver or
            SignalKind.ExternalProcess => CoopCompatScan.Category.ThinAdapter,
        SignalKind.RuntimeObject or SignalKind.CustomPartyComponent or SignalKind.CustomDecision or
            SignalKind.AgentWrite or SignalKind.OwnThread or SignalKind.Native or
            SignalKind.CoopPatchConflict => CoopCompatScan.Category.RealWork,
        SignalKind.SaveSystemPatch => CoopCompatScan.Category.Blocked,
        _ => null,
    };
}
