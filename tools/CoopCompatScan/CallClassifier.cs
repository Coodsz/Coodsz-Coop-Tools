using Mono.Cecil;
using Mono.Cecil.Cil;

namespace CoopCompatScan;

/// <summary>How the analyzer records a classified call.</summary>
internal enum CallUse
{
    /// <summary>Recorded as found.</summary>
    Plain,

    /// <summary>A game write: recorded, and also traced back to any UI root that reaches it.</summary>
    Write,

    /// <summary>A MainHero style read: recorded only when it can run outside the player's own UI.</summary>
    PlayerRead,
}

/// <summary>What one outside call means for Coop.</summary>
internal sealed record CallSignal(SignalKind Kind, string Detail, CallUse Use);

/// <summary>
/// Decides what a call from mod code into the game or .NET means, from the call alone (and, for a read named game
/// call, the game method's own body), so each rule reads on its own. It records nothing itself.
/// </summary>
internal static class CallClassifier
{
    /// <summary>The signal for one call, or null when the call doesn't matter to Coop.</summary>
    /// <param name="isNew">True for a constructor call (newobj).</param>
    /// <param name="callee">The called method.</param>
    /// <param name="inModelLogic">True inside a game model's methods other than its constructors.</param>
    internal static CallSignal? Classify(bool isNew, MethodReference callee, bool inModelLogic)
    {
        var type = callee.DeclaringType.GetElementType().FullName;
        var name = callee.Name;
        var member = GameApi.MemberKey(type, name);

        // A MonoMod detour (Hook, ILHook, Detour) patches a method the way Harmony does, with a target the scan can't read.
        if (type.StartsWith("MonoMod.RuntimeDetour.", StringComparison.Ordinal))
            return new(SignalKind.DynamicPatch, "MonoMod detour: " + member, CallUse.Plain);
        if (isNew && GameApi.RuntimeObjectTypes.Contains(type)) return new(SignalKind.RuntimeObject, "new " + type, CallUse.Write);
        if (IsObjectFactory(type, name))
        {
            // A start up definition (skill effect, perk) is fine at load, so it carries no category of its own; it is
            // still traced, so registering one from a button becomes a client initiated write.
            var kind = RegistersDefinitionOnly(type, callee) ? SignalKind.DefinitionRegistration : SignalKind.RuntimeObject;
            return new(kind, member, CallUse.Write);
        }
        if (GameApi.AgentWrites.Contains((type, name))) return new(SignalKind.AgentWrite, member, CallUse.Write);
        if (type == GameApi.DataStore && name == "SyncData") return new(SignalKind.SavedState, "IDataStore.SyncData", CallUse.Plain);
        if (IsTimeControl(type, name)) return new(SignalKind.TimeControl, member, CallUse.Plain);
        if (GameApi.PlayerReads.Contains((type, name))) return new(SignalKind.MainHeroUse, member, CallUse.PlayerRead);
        if (ForEffect(StateEffect(type, name, callee), SignalKind.StateCall, member) is { } stateCall) return stateCall;
        if (ForEffect(MissionEffect(type, name, callee), SignalKind.MissionStateCall, member) is { } missionCall) return missionCall;
        if (inModelLogic && IsCollectionWrite(type, name))
            return new(SignalKind.ModelCache, $"model changes a {type} outside its constructor", CallUse.Plain);
        if (IsConfigRead(type, name)) return new(SignalKind.ConfigFile, member, CallUse.Plain);
        if (IsThread(isNew, type, name)) return new(SignalKind.OwnThread, member, CallUse.Plain);
        if (type == "System.Diagnostics.Process" && name == "Start") return new(SignalKind.ExternalProcess, member, CallUse.Plain);
        if (type == "System.Runtime.InteropServices.Marshal" && name == "GetDelegateForFunctionPointer")
            return new(SignalKind.Native, member, CallUse.Plain);
        if (IsUnfollowable(isNew, type, name)) return new(SignalKind.UnfollowableCode, member, CallUse.Plain);
        return null;
    }

    /// <summary>What a call does to game state, as far as its name and the game method's own body tell.</summary>
    private enum Effect
    {
        /// <summary>Only reads, or isn't a game state call at all.</summary>
        Reads,

        /// <summary>Can change game state.</summary>
        Writes,

        /// <summary>Named like a read, but the game method's body was found and couldn't be decoded.</summary>
        Unknown,
    }

    /// <summary>The signal for a call with this effect: the given write kind, unresolved when unknown, or none for a read.</summary>
    private static CallSignal? ForEffect(Effect effect, SignalKind writeKind, string member) => effect switch
    {
        Effect.Writes => new(writeKind, member, CallUse.Write),
        Effect.Unknown => new(SignalKind.UnreadableAssembly, "game method body could not be read: " + member, CallUse.Plain),
        _ => null,
    };

    private static Effect WritesWhen(bool writes) => writes ? Effect.Writes : Effect.Reads;

    /// <summary>True for Campaign members that change map time or its speed.</summary>
    internal static bool IsTimeControl(string type, string name)
    {
        var isTimeMember = name is "set_TimeControlMode" or "set_SpeedUpMultiplier" or "SetTimeSpeed" or "TickMapTime";
        return type == GameApi.Campaign && isTimeMember;
    }

    /// <summary>
    /// A call that creates or registers a game object: an MBObjectManager, Clan, Kingdom or HeroCreator factory, or a
    /// party component's Create method.
    /// </summary>
    private static bool IsObjectFactory(string type, string name)
    {
        var isFactory = GameApi.RuntimeObjectCalls.Any(c => c.Type == type && name.StartsWith(c.MethodPrefix, StringComparison.Ordinal));
        var createsPartyComponent = GameApi.IsPartyComponentBase(type) && name.StartsWith("Create", StringComparison.Ordinal);
        return isFactory || createsPartyComponent;
    }

    /// <summary>
    /// An MBObjectManager call whose generic argument is a definition every PC registers the same way at start (skill
    /// effects, perks, traits), not a runtime object like an item, troop, hero or settlement.
    /// </summary>
    private static bool RegistersDefinitionOnly(string type, MethodReference callee)
    {
        if (type != GameApi.ObjectManager || callee is not GenericInstanceMethod { GenericArguments.Count: 1 } generic)
            return false;
        var argument = generic.GenericArguments[0];
        return !argument.IsGenericParameter && GameApi.DefinitionTypes.Contains(argument.GetElementType().FullName);
    }

    /// <summary>
    /// A call that can change campaign or shared game state (Game.PlayerTroop, Hero.Heal): any call on a game state type
    /// without a read name, or a read named one whose game body writes, when the game DLLs can be read.
    /// </summary>
    private static Effect StateEffect(string type, string name, MethodReference callee)
    {
        // MBRandom's members (getters such as RandomFloat included) advance or reseed the campaign's saved generator, so
        // read style names don't apply; only the Nondeterministic ones use a private generator.
        if (type == GameApi.MBRandom) return WritesWhen(!name.Contains("Nondeterministic", StringComparison.Ordinal));
        // Extensions' random helpers (Shuffle, GetRandomElement and its variants) draw from the same campaign generator;
        // its other helpers hold no state.
        if (type == GameApi.CoreExtensions)
            return WritesWhen(name.StartsWith("Shuffle", StringComparison.Ordinal) || name.Contains("Random", StringComparison.Ordinal));
        var ns = GameApi.NamespaceOf(type);
        var holdsNoState = GameApi.NoStateTypes.Contains(type);
        if (!GameApi.IsStateNamespace(ns) || holdsNoState) return Effect.Reads;
        if (ns == GameApi.ActionsNamespace) return WritesWhen(name.StartsWith("Apply", StringComparison.Ordinal));
        return EffectByNameOrBody(name, callee);
    }

    /// <summary>
    /// A call that can change battle state (agents, teams, formations, the mission) outside the explicit agent writes:
    /// any battle call without a read name, or a read named one whose game body writes.
    /// </summary>
    private static Effect MissionEffect(string type, string name, MethodReference callee)
    {
        // Module start up types (MBSubModuleBase, Module) sit in the battle namespace but hold no battle state.
        var holdsBattleState = !GameApi.IsLifecycleType(type) && GameApi.IsMissionNamespace(GameApi.NamespaceOf(type));
        return holdsBattleState ? EffectByNameOrBody(name, callee) : Effect.Reads;
    }

    private static Effect EffectByNameOrBody(string name, MethodReference callee)
    {
        if (!GameApi.IsReadName(name)) return Effect.Writes;
        return name == ".ctor" ? Effect.Reads : GameBodyEffect(callee);
    }

    /// <summary>
    /// Writes when the called game method's own IL writes a field, or calls a setter or a method without a read name.
    /// Reads when there is no body to check (no game DLLs, or an abstract or extern method), so the name decides.
    /// Unknown when the body is there but can't be decoded: the name alone must not make the call look safe.
    /// </summary>
    private static Effect GameBodyEffect(MethodReference callee)
    {
        var definition = CecilSafe.Resolve(callee);
        if (definition == null || !definition.HasBody) return Effect.Reads;
        if (CecilSafe.DecodeError(definition) != null) return Effect.Unknown;
        foreach (var instruction in definition.Body.Instructions)
        {
            if (instruction.OpCode.Code is Code.Stfld or Code.Stsfld) return Effect.Writes;
            var isCall = instruction.OpCode.Code is Code.Call or Code.Callvirt;
            if (!isCall || instruction.Operand is not MethodReference inner) continue;
            var callsStateWrite = IsStateNamespaceCall(inner) && !GameApi.IsReadName(inner.Name);
            if (callsStateWrite) return Effect.Writes;
        }
        return Effect.Reads;
    }

    private static bool IsStateNamespaceCall(MethodReference method) =>
        GameApi.IsGameStateOrBattleNamespace(GameApi.NamespaceOf(method.DeclaringType.GetElementType().FullName));

    private static bool IsCollectionWrite(string type, string name) =>
        type.StartsWith("System.Collections", StringComparison.Ordinal) &&
        name is "Add" or "set_Item" or "TryAdd" or "Remove" or "Clear" or "AddOrUpdate" or "GetOrAdd";

    private static bool IsConfigRead(string type, string name) => type switch
    {
        "System.IO.File" => name is "ReadAllText" or "ReadAllLines" or "ReadAllBytes" or "OpenRead" or "OpenText",
        "System.Xml.XmlDocument" or "System.Xml.Linq.XDocument" or "System.Xml.Linq.XElement" => name == "Load",
        "Newtonsoft.Json.JsonConvert" or "System.Text.Json.JsonSerializer" => name.StartsWith("Deserialize", StringComparison.Ordinal),
        "System.Xml.Serialization.XmlSerializer" => name == "Deserialize",
        _ => false,
    };

    private static bool IsThread(bool isNew, string type, string name) => type switch
    {
        "System.Threading.Thread" or "System.Threading.Timer" or "System.Timers.Timer" => isNew,
        "System.Threading.Tasks.Task" => name == "Run",
        "System.Threading.Tasks.TaskFactory" => name == "StartNew",
        "System.Threading.ThreadPool" => name.StartsWith("QueueUserWorkItem", StringComparison.Ordinal),
        "System.Threading.Tasks.Parallel" => name.StartsWith("For", StringComparison.Ordinal),
        _ => false,
    };

    /// <summary>
    /// Code the scan can't follow: writes and calls through reflection, Harmony's reflection helpers, and code built at
    /// runtime (DynamicMethod, IL generators, compiled expression trees).
    /// </summary>
    private static bool IsUnfollowable(bool isNew, string type, string name)
    {
        if (GameApi.IsAccessTools(type))
            return name is "FieldRefAccess" or "StaticFieldRefAccess" or "MethodDelegate" or "GetDelegate" or "GetDeclaredDelegate" or
                "GetPropertySetterDelegate" or "GetDeclaredPropertySetterDelegate";
        var isTraverse = type == "HarmonyLib.Traverse" || type.EndsWith(".Traverse2", StringComparison.Ordinal);
        if (isTraverse) return name is "SetValue" or "GetValue";
        return type switch
        {
            "System.Reflection.FieldInfo" or "System.Reflection.PropertyInfo" => name == "SetValue",
            "System.Reflection.MethodBase" or "System.Reflection.MethodInfo" or "System.Reflection.ConstructorInfo" => name == "Invoke",
            "System.Activator" => name == "CreateInstance",
            "System.Delegate" => name == "CreateDelegate",
            "System.Reflection.Emit.DynamicMethod" => isNew || name == "CreateDelegate",
            "System.Reflection.Emit.ILGenerator" => name == "Emit",
            "System.Linq.Expressions.LambdaExpression" or "System.Linq.Expressions.Expression`1" => name == "Compile",
            _ => false,
        };
    }
}
