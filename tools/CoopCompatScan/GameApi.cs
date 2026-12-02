namespace CoopCompatScan;

/// <summary>
/// The game, MCM and Harmony names the scan matches on. Names are matched as text, so the scan needs no game DLLs;
/// they were checked against the decompiled Bannerlord 1.5.7 assemblies.
/// </summary>
internal static class GameApi
{
    internal const string CampaignBehaviorBase = "TaleWorlds.CampaignSystem.CampaignBehaviorBase";
    internal const string DataStore = "TaleWorlds.CampaignSystem.IDataStore";
    internal const string GameModel = "TaleWorlds.Core.GameModel";
    internal const string KingdomDecision = "TaleWorlds.CampaignSystem.Election.KingdomDecision";
    internal const string PartyComponent = "TaleWorlds.CampaignSystem.Party.PartyComponents.PartyComponent";
    internal const string SaveableTypeDefiner = "TaleWorlds.SaveSystem.SaveableTypeDefiner";
    internal const string ViewModel = "TaleWorlds.Library.ViewModel";
    internal const string MissionBehavior = "TaleWorlds.MountAndBlade.MissionBehavior";
    internal const string Hero = "TaleWorlds.CampaignSystem.Hero";
    internal const string Clan = "TaleWorlds.CampaignSystem.Clan";
    internal const string MobileParty = "TaleWorlds.CampaignSystem.Party.MobileParty";
    internal const string Campaign = "TaleWorlds.CampaignSystem.Campaign";
    internal const string Agent = "TaleWorlds.MountAndBlade.Agent";
    internal const string Mission = "TaleWorlds.MountAndBlade.Mission";
    internal const string HarmonyPatchAttribute = "HarmonyLib.HarmonyPatch";
    internal const string HarmonyPrefixAttribute = "HarmonyLib.HarmonyPrefix";
    internal const string HarmonyPostfixAttribute = "HarmonyLib.HarmonyPostfix";
    internal const string HarmonyTranspilerAttribute = "HarmonyLib.HarmonyTranspiler";
    internal const string HarmonyFinalizerAttribute = "HarmonyLib.HarmonyFinalizer";
    internal const string HarmonyTargetMethodAttribute = "HarmonyLib.HarmonyTargetMethod";
    internal const string HarmonyTargetMethodsAttribute = "HarmonyLib.HarmonyTargetMethods";
    internal const string Harmony = "HarmonyLib.Harmony";
    internal const string AccessTools = "HarmonyLib.AccessTools";
    internal const string ObjectManager = "TaleWorlds.ObjectSystem.MBObjectManager";
    internal const string SubModuleBase = "TaleWorlds.MountAndBlade.MBSubModuleBase";
    internal const string MBInformationManager = "TaleWorlds.Core.MBInformationManager";
    internal const string MBRandom = "TaleWorlds.Core.MBRandom";
    internal const string CoreExtensions = "TaleWorlds.Core.Extensions";
    internal const string InquiryElement = "TaleWorlds.Core.InquiryElement";
    internal const string MultiSelectionInquiryData = "TaleWorlds.Core.MultiSelectionInquiryData";
    internal const string Kingdom = "TaleWorlds.CampaignSystem.Kingdom";
    internal const string CharacterObject = "TaleWorlds.CampaignSystem.CharacterObject";
    internal const string CampaignNamespace = "TaleWorlds.CampaignSystem";
    internal const string ActionsNamespace = "TaleWorlds.CampaignSystem.Actions";
    internal const string ObjectSystemNamespace = "TaleWorlds.ObjectSystem";

    /// <summary>True for a namespace that only draws screens, view models or input.</summary>
    internal static bool IsUiNamespace(string ns) =>
        ns.Contains("ViewModelCollection", StringComparison.Ordinal) ||
        ns.Contains("GauntletUI", StringComparison.Ordinal) ||
        ns.Contains("ScreenSystem", StringComparison.Ordinal) ||
        ns.Split('.').Any(part => part is "View" or "Views" or "ViewModels" or "Screens" or "MissionViews");

    /// <summary>Module start up types: patching them changes load order, not game state.</summary>
    internal static bool IsLifecycleType(string fullName) =>
        fullName is SubModuleBase or "TaleWorlds.MountAndBlade.Module" or
            "TaleWorlds.Engine.Utilities" or "TaleWorlds.ModuleManager.ModuleHelper";

    /// <summary>True for a battle namespace (not its views).</summary>
    internal static bool IsMissionNamespace(string ns)
    {
        var isBattle = ns.StartsWith("TaleWorlds.MountAndBlade", StringComparison.Ordinal) ||
                       ns.StartsWith("SandBox.Missions", StringComparison.Ordinal);
        return isBattle && !IsUiNamespace(ns);
    }

    /// <summary>True for a namespace that holds campaign or shared game state.</summary>
    internal static bool IsStateNamespace(string ns)
    {
        var isGameState = StateNamespaces.Any(prefix => ns.StartsWith(prefix, StringComparison.Ordinal));
        return isGameState && !IsUiNamespace(ns) && !IsMissionNamespace(ns);
    }

    /// <summary>True for a namespace with campaign, shared game or battle state (not UI).</summary>
    internal static bool IsGameStateOrBattleNamespace(string ns) => IsStateNamespace(ns) || IsMissionNamespace(ns);

    private static readonly string[] StateNamespaces =
    {
        CampaignNamespace, "TaleWorlds.Core", ObjectSystemNamespace, "SandBox", "StoryMode",
    };

    internal static bool IsSaveNamespace(string ns) =>
        ns.StartsWith("TaleWorlds.SaveSystem", StringComparison.Ordinal);

    /// <summary>Base types that make a mod type a screen or view model.</summary>
    internal static bool IsUiBase(string fullName)
    {
        var ns = NamespaceOf(fullName);
        return fullName == ViewModel || IsUiNamespace(ns);
    }

    /// <summary>MCM settings base classes (global, per save, per campaign, fluent).</summary>
    internal static bool IsMcmSettingsBase(string fullName) =>
        fullName.StartsWith("MCM.", StringComparison.Ordinal) &&
        fullName.Contains("Settings", StringComparison.Ordinal);

    /// <summary>A base type that is a vanilla game model (DefaultXxxModel or a model interface class).</summary>
    internal static bool IsModelBase(string fullName)
    {
        if (fullName == GameModel) return true;
        var inModelNamespace = fullName.StartsWith("TaleWorlds.CampaignSystem.GameComponents.", StringComparison.Ordinal) ||
                               fullName.StartsWith("TaleWorlds.CampaignSystem.ComponentInterfaces.", StringComparison.Ordinal);
        return inModelNamespace && fullName.EndsWith("Model", StringComparison.Ordinal);
    }

    /// <summary>The vanilla party component base class or one of its game subclasses (lord, caravan, bandit and so on).</summary>
    internal static bool IsPartyComponentBase(string fullName)
    {
        if (fullName == PartyComponent) return true;
        var inComponentNamespace = fullName.StartsWith("TaleWorlds.CampaignSystem.Party.PartyComponents.", StringComparison.Ordinal);
        return inComponentNamespace && fullName.EndsWith("PartyComponent", StringComparison.Ordinal);
    }

    /// <summary>Game types whose construction makes an object Coop has to know about.</summary>
    internal static readonly HashSet<string> RuntimeObjectTypes = new(StringComparer.Ordinal)
    {
        "TaleWorlds.CampaignSystem.Settlements.Settlement",
        Kingdom,
        Clan,
        MobileParty,
        Hero,
        CharacterObject,
        "TaleWorlds.Core.ItemObject",
        "TaleWorlds.Core.BasicCharacterObject",
        "TaleWorlds.Core.WeaponDesign",
    };

    /// <summary>Calls that create or register runtime objects, as type and method name prefix.</summary>
    internal static readonly (string Type, string MethodPrefix)[] RuntimeObjectCalls =
    {
        (ObjectManager, "RegisterObject"),
        (ObjectManager, "RegisterPresumedObject"),
        (ObjectManager, "CreateObject"),
        (Clan, "CreateClan"),
        (Clan, "CreateCompanionToLordClan"),
        (Kingdom, "CreateKingdom"),
        (MobileParty, "CreateParty"),
        ("TaleWorlds.CampaignSystem.HeroCreator", "Create"),
        (CharacterObject, "CreateFrom"),
        (Hero, "CreateHero"),
        ("TaleWorlds.Core.Crafting", "CreateCraftedWeapon"),
    };

    /// <summary>Agent and mission calls that change a battle (not just how it looks).</summary>
    internal static readonly (string Type, string Method)[] AgentWrites =
    {
        (Agent, "set_Health"), (Agent, "Die"), (Agent, "MakeDead"), (Agent, "RegisterBlow"),
        (Agent, "TeleportToPosition"), (Agent, "SetTeam"), (Agent, "set_Controller"), (Agent, "ChangeMorale"),
        (Agent, "SetMorale"), (Agent, "SetWeaponAmountInSlot"), (Agent, "ChangeWeaponHitPoints"),
        (Agent, "EquipItemsFromSpawnEquipment"), (Agent, "Retreat"), (Agent, "FadeOut"),
        (Mission, "SpawnAgent"), (Mission, "SpawnTroop"), (Mission, "SpawnWeaponWithNewEntity"),
        (Mission, "SpawnAttachedWeaponOnSpawnPoint"), (Mission, "KillAgentCheat"),
    };

    /// <summary>Reads of the player's own hero, clan or party: Hero.MainHero and friends.</summary>
    internal static readonly HashSet<(string Type, string Method)> PlayerReads = new()
    {
        (Hero, "get_MainHero"), (Clan, "get_PlayerClan"), (MobileParty, "get_MainParty"),
    };

    /// <summary>Game state namespace types whose calls never change game state: registration, and stateless helpers.</summary>
    internal static readonly HashSet<string> NoStateTypes = new(StringComparer.Ordinal)
    {
        // Registration: these only hook things up.
        "TaleWorlds.CampaignSystem.CampaignGameStarter",
        "TaleWorlds.CampaignSystem.CampaignEvents",
        "TaleWorlds.CampaignSystem.MbEvent",
        "TaleWorlds.CampaignSystem.MbEvent`1",
        "TaleWorlds.CampaignSystem.MbEvent`2",
        "TaleWorlds.CampaignSystem.MbEvent`3",
        "TaleWorlds.CampaignSystem.MbEvent`4",
        "TaleWorlds.CampaignSystem.MbEvent`5",
        DataStore,
        "TaleWorlds.Core.GameModelsManager",
        "TaleWorlds.Core.IGameStarter",
        "TaleWorlds.Core.BasicGameStarter",
        // Helpers in TaleWorlds.Core that hold no game state (popups, text), checked in the 1.5.7 DLLs. MBRandom is not one:
        // its seeded methods advance the campaign's saved random generator (see CallClassifier.StateEffect).
        "TaleWorlds.Core.GameTexts",
        MBInformationManager,
        InquiryElement,
        MultiSelectionInquiryData,
    };

    /// <summary>Method name starts that only read; every other call on a campaign type is treated as a possible write.</summary>
    private static readonly string[] ReadPrefixes =
    {
        "get_", "Get", "Is", "Has", "Can", "Find", "Calculate", "Count", "Contains", "ToString", "Equals", "op_", "TryGet",
    };

    /// <summary>Words that mean a write even after a read style start (GetOrCreate, FindAndRemove).</summary>
    private static readonly string[] WriteWords = { "Create", "Add", "Set", "Update", "Change", "Remove", "Register", "Apply", "Make" };

    /// <summary>
    /// True for a method name that reads by its name (getters, Get, Is, Find, Calculate and the like, with no write
    /// word in it) or a constructor. The name is only a first filter: with the game DLLs the body is checked too.
    /// </summary>
    internal static bool IsReadName(string name)
    {
        if (name == ".ctor") return true;
        var prefix = ReadPrefixes.FirstOrDefault(p => name.StartsWith(p, StringComparison.Ordinal));
        if (prefix == null) return false;
        var rest = name[prefix.Length..];
        return !WriteWords.Any(w => rest.Contains(w, StringComparison.Ordinal));
    }

    /// <summary>
    /// Object types every PC registers the same way at start (all derive from PropertyObject, or are fixed definitions
    /// such as building and workshop types), checked in the 1.5.7 DLLs. Registering one of these is not a runtime object.
    /// </summary>
    internal static readonly HashSet<string> DefinitionTypes = new(StringComparer.Ordinal)
    {
        "TaleWorlds.CampaignSystem.SkillEffect",
        "TaleWorlds.CampaignSystem.CharacterDevelopment.PerkObject",
        "TaleWorlds.CampaignSystem.CharacterDevelopment.TraitObject",
        "TaleWorlds.CampaignSystem.CharacterDevelopment.FeatObject",
        "TaleWorlds.CampaignSystem.PolicyObject",
        "TaleWorlds.CampaignSystem.Concept",
        "TaleWorlds.CampaignSystem.Issues.IssueEffect",
        "TaleWorlds.CampaignSystem.Settlements.Buildings.BuildingType",
        "TaleWorlds.CampaignSystem.Settlements.Workshops.WorkshopType",
        "TaleWorlds.Core.SkillObject",
        "TaleWorlds.Core.CharacterAttribute",
        "TaleWorlds.Core.BannerEffect",
    };

    /// <summary>Methods that hand a delegate to a dialog, menu or popup the player clicks.</summary>
    internal static bool IsUiCallbackSink(string declaringType, string method) =>
        declaringType switch
        {
            "TaleWorlds.CampaignSystem.CampaignGameStarter" =>
                method.StartsWith("AddPlayerLine", StringComparison.Ordinal) ||
                method.StartsWith("AddDialogLine", StringComparison.Ordinal) ||
                method.StartsWith("AddGameMenu", StringComparison.Ordinal) ||
                method.StartsWith("AddWaitGameMenu", StringComparison.Ordinal) ||
                method.StartsWith("AddRepeatablePlayerLine", StringComparison.Ordinal),
            "TaleWorlds.Library.InquiryData" or "TaleWorlds.Library.TextInquiryData" or
                MultiSelectionInquiryData or InquiryElement => method == ".ctor",
            "TaleWorlds.Library.InformationManager" or MBInformationManager =>
                method.StartsWith("Show", StringComparison.Ordinal),
            _ => declaringType.StartsWith("TaleWorlds.CampaignSystem.GameMenus.", StringComparison.Ordinal) ||
                 declaringType.StartsWith("TaleWorlds.CampaignSystem.Conversation.", StringComparison.Ordinal),
        };

    /// <summary>A hotkey read: the method that reads it runs on the player's PC.</summary>
    internal static bool IsKeyRead(string declaringType, string method)
    {
        var isInput = declaringType is "TaleWorlds.InputSystem.Input" or "TaleWorlds.Engine.Input" or "TaleWorlds.InputSystem.IInputContext";
        return isInput && method.StartsWith("IsKey", StringComparison.Ordinal);
    }

    /// <summary>Source libraries many mods compile in (BUTR shared helpers, .NET interop shims).</summary>
    internal static bool IsEmbeddedLibrary(string typeFullName) =>
        typeFullName.StartsWith("HarmonyLib.BUTR.", StringComparison.Ordinal) ||
        typeFullName.StartsWith("Bannerlord.BUTR.Shared.", StringComparison.Ordinal) ||
        typeFullName.StartsWith("Bannerlord.ModuleManager.", StringComparison.Ordinal) ||
        typeFullName.StartsWith("Bannerlord.ModuleLoader.", StringComparison.Ordinal) ||
        typeFullName == "Interop" || typeFullName.StartsWith("Interop/", StringComparison.Ordinal);

    /// <summary>A Windows system DLL named in a DllImport.</summary>
    internal static bool IsWindowsLibrary(string library)
    {
        var name = Path.GetFileNameWithoutExtension(library).ToLowerInvariant();
        return name is "kernel32" or "user32" or "ntdll" or "advapi32" or "shell32" or "ole32" or "gdi32" or "shlwapi" or
            "dwmapi" or "psapi" or "version" or "winmm" or "comctl32" or "comdlg32" or "oleaut32";
    }

    /// <summary>A class with AccessTools style member lookups (Harmony's own or BUTR's AccessTools2).</summary>
    internal static bool IsAccessTools(string fullName) =>
        fullName == AccessTools || fullName.EndsWith(".AccessTools2", StringComparison.Ordinal);

    /// <summary>A call that applies a Harmony patch by hand (Harmony.Patch, or BUTR's TryPatch extension).</summary>
    internal static bool IsPatchCall(string declaringType, string method)
    {
        if (declaringType == Harmony) return method == "Patch";
        var isButrExtension = declaringType.EndsWith(".HarmonyExtensions", StringComparison.Ordinal);
        var isPatchName = method is "TryPatch" or "Patch";
        return isButrExtension && isPatchName;
    }

    /// <summary>
    /// A Harmony call that applies patches the scan doesn't read from its arguments: PatchProcessor.Patch (built up with
    /// AddPrefix and friends) and Harmony.PatchCategory. Each one is an unresolved patch.
    /// </summary>
    internal static bool IsOpaquePatchCall(string declaringType, string method) =>
        (declaringType, method) is ("HarmonyLib.PatchProcessor", "Patch") or (Harmony, "PatchCategory") or (Harmony, "PatchAllUncategorized");

    /// <summary>A member as DeclaringType::Name, the one key form every part of the scan uses.</summary>
    internal static string MemberKey(string declaringType, string name) => $"{declaringType}::{name}";

    /// <summary>The two parts of a <see cref="MemberKey"/>.</summary>
    internal static (string Type, string Name) SplitKey(string key)
    {
        var at = key.IndexOf("::", StringComparison.Ordinal);
        return (key[..at], key[(at + 2)..]);
    }

    internal static string NamespaceOf(string fullName)
    {
        var generic = fullName.IndexOf('<');
        var plain = generic >= 0 ? fullName[..generic] : fullName;
        var nested = plain.IndexOf('/');
        if (nested >= 0) plain = plain[..nested];
        var dot = plain.LastIndexOf('.');
        return dot < 0 ? string.Empty : plain[..dot];
    }
}
