using Mono.Cecil;
using Mono.Cecil.Cil;

namespace CoopCompatScan;

/// <summary>
/// Finds the signals in a set of mod assemblies. It reads IL only. Calls are followed through the mod's own methods,
/// delegates and virtual overrides, so a click handler that reaches a game write through a helper is still caught.
/// </summary>
internal sealed class Analyzer
{
    private readonly List<TypeDefinition> _types;
    private readonly HashSet<TypeDefinition> _typeSet;
    private readonly HashSet<MethodDefinition> _methods;
    private readonly CallGraph _graph;
    private readonly HashSet<MethodDefinition> _uiRoots = new();
    private readonly Dictionary<MethodDefinition, List<Signal>> _writes = new();
    private readonly Dictionary<MethodDefinition, List<Signal>> _playerReads = new();
    private readonly Dictionary<TypeDefinition, IReadOnlyList<string>> _bases = new();
    private readonly CoopCatalogue _coop;
    private readonly HashSet<MethodDefinition> _readable = new();
    private readonly HashSet<MethodDefinition> _patchMethods = new();
    private readonly SignalSet _signals = new();

    private Analyzer(IEnumerable<TypeDefinition> types, CoopCatalogue coop)
    {
        // Helper libraries compiled into many mods (BUTR's shared sources) are read as outside calls, like the real
        // Harmony they wrap, so their own reflection and patch plumbing is not blamed on every mod that bundles them.
        _types = types.Where(t => !GameApi.IsEmbeddedLibrary(t.FullName)).ToList();
        _typeSet = _types.ToHashSet();
        _methods = _types.SelectMany(t => t.Methods).ToHashSet();
        _graph = new CallGraph(_methods);
        _coop = coop;
    }

    /// <summary>All signals for the given types (normally every type in the mod's assemblies).</summary>
    internal static IReadOnlyList<Signal> Run(IEnumerable<TypeDefinition> types, CoopCatalogue coop) =>
        new Analyzer(types, coop).Analyze();

    private IReadOnlyList<Signal> Analyze()
    {
        DecodeBodies();
        ReadTypes();
        ReadPatches();
        foreach (var method in _readable) ReadBody(method);
        ReadNativeImports();
        TraceUiWrites();
        ReportServerPlayerReads();
        ReportLateDefinitionRegistrations();
        return _signals.ToList();
    }

    /// <summary>MBSubModuleBase methods that run once while the game loads, the same way on every PC.</summary>
    private static readonly HashSet<string> StartupMethods = new(StringComparer.Ordinal)
    {
        "OnSubModuleLoad", "OnBeforeInitialModuleScreenSetAsRoot", "OnGameStart", "InitializeGameStarter", "RegisterSubModuleObjects",
    };

    /// <summary>
    /// Registering a start up definition (skill effect, perk) is only harmless at start up, where every PC registers the
    /// same one. Unless the registering method is reached from a module's start up methods and from nothing else (no
    /// event handler, tick, patch or UI root), it is treated as a runtime object.
    /// </summary>
    private void ReportLateDefinitionRegistrations()
    {
        var registrations = _writes.Where(w => w.Value.Any(s => s.Kind == SignalKind.DefinitionRegistration)).ToList();
        if (registrations.Count == 0) return;

        var startupEntries = _methods.Where(IsStartupMethod).ToHashSet();
        var startupReached = _graph.Reach(startupEntries);
        var otherReached = _graph.Reach(GameEntryPoints().Where(m => !startupEntries.Contains(m)).Concat(_uiRoots));
        foreach (var (method, signals) in registrations)
        {
            var onlyAtStartup = startupReached.Contains(method) && !otherReached.Contains(method);
            if (onlyAtStartup) continue;
            foreach (var signal in signals.Where(s => s.Kind == SignalKind.DefinitionRegistration))
                _signals.Add(SignalKind.RuntimeObject, signal.Location, signal.Detail + " (not only at module start up)");
        }
    }

    private bool IsStartupMethod(MethodDefinition method) =>
        StartupMethods.Contains(method.Name) && BaseChain(method.DeclaringType).Contains(GameApi.SubModuleBase);

    private void ReadTypes()
    {
        foreach (var type in _types)
        {
            var bases = BaseChain(type);
            var location = type.FullName;
            var uiBase = bases.FirstOrDefault(GameApi.IsUiBase);
            if (uiBase != null)
            {
                _signals.Add(SignalKind.UiType, location, uiBase);
                foreach (var method in type.Methods) _uiRoots.Add(method);
            }
            else if (bases.Contains(GameApi.MissionBehavior))
            {
                _signals.Add(SignalKind.MissionBehavior, location, GameApi.MissionBehavior);
            }
            if (bases.Contains(GameApi.CampaignBehaviorBase))
                _signals.Add(SignalKind.CampaignBehavior, location, GameApi.CampaignBehaviorBase);
            if (bases.FirstOrDefault(GameApi.IsModelBase) is { } model)
                _signals.Add(SignalKind.ModelOverride, location, model);
            if (bases.FirstOrDefault(GameApi.IsMcmSettingsBase) is { } settings)
                _signals.Add(SignalKind.McmSettings, location, settings);
            if (bases.FirstOrDefault(GameApi.IsPartyComponentBase) is { } component)
                _signals.Add(SignalKind.CustomPartyComponent, location, component);
            if (bases.Contains(GameApi.KingdomDecision))
                _signals.Add(SignalKind.CustomDecision, location, GameApi.KingdomDecision);
            if (bases.Contains(GameApi.SaveableTypeDefiner))
                _signals.Add(SignalKind.SavedState, location, "adds saveable types to the save");
        }
    }

    private void ReadPatches()
    {
        foreach (var patch in HarmonyPatches.Read(_types, _readable.Contains))
        {
            if (patch.PatchMethod != null) _patchMethods.Add(patch.PatchMethod);
            if (patch.TargetKey is null)
            {
                _signals.Add(SignalKind.DynamicPatch, patch.Location, "patch target not readable from constants");
                continue;
            }
            // A known target with a hook the scan can't read (from a dependency, or a value it can't follow): what the
            // hook does is unknown, so the target alone must not make the mod look safe.
            if (patch.PatchMethod is null)
                _signals.Add(SignalKind.DynamicPatch, patch.Location, "patch method not readable for " + patch.TargetKey);
            var target = PatchTarget.From(patch.TargetKey);
            ReadPatchTarget(patch, target);
            ReadCoopOverlap(patch, target);
        }
    }

    /// <summary>A known patch target: its key and the type and method name it splits into, split once.</summary>
    private readonly record struct PatchTarget(string Key, string Type, string Name)
    {
        internal static PatchTarget From(string key)
        {
            var (type, name) = GameApi.SplitKey(key);
            return new PatchTarget(key, type, name);
        }
    }

    /// <summary>What the patched method is: UI, save system, time, start up, battle or campaign state.</summary>
    private void ReadPatchTarget(HarmonyPatch patch, PatchTarget target)
    {
        var ns = GameApi.NamespaceOf(target.Type);
        if (GameApi.IsUiNamespace(ns))
        {
            _signals.Add(SignalKind.UiHarmonyTarget, patch.Location, target.Key);
            if (patch.PatchMethod != null) _uiRoots.Add(patch.PatchMethod);
        }
        else if (GameApi.IsSaveNamespace(ns))
            _signals.Add(patch.CanReplace ? SignalKind.SaveSystemPatch : SignalKind.SaveSystemObserver, patch.Location, target.Key);
        else if (CallClassifier.IsTimeControl(target.Type, target.Name))
            _signals.Add(SignalKind.TimeControl, patch.Location, target.Key);
        else if (GameApi.IsLifecycleType(target.Type))
            _signals.Add(SignalKind.LifecycleHarmonyTarget, patch.Location, target.Key);
        else if (GameApi.IsMissionNamespace(ns))
            _signals.Add(SignalKind.MissionHarmonyTarget, patch.Location, target.Key);
        else if (GameApi.IsStateNamespace(ns))
            _signals.Add(SignalKind.StateHarmonyTarget, patch.Location, target.Key);
    }

    /// <summary>A patch on Coop itself, or on a game method Coop also patches.</summary>
    private void ReadCoopOverlap(HarmonyPatch patch, PatchTarget target)
    {
        if (_coop.OwnsType(target.Type))
        {
            _signals.Add(SignalKind.CoopPatchOrder, patch.Location, "patches Coop itself: " + target.Key);
        }
        else if (_coop.Patches(target.Key))
        {
            if (patch.SkipsOriginal)
                _signals.Add(SignalKind.CoopPatchConflict, patch.Location, "prefix can skip Coop's patch on " + target.Key);
            else
                _signals.Add(SignalKind.CoopPatchOrder, patch.Location, "Coop also patches " + target.Key);
        }
    }

    /// <summary>
    /// Decodes every method body once, before any pass reads them. A body that can't be decoded becomes an unresolved
    /// signal and is left out of every later pass, instead of stopping the scan.
    /// </summary>
    private void DecodeBodies()
    {
        foreach (var method in _methods.Where(m => m.HasBody))
        {
            if (CecilSafe.DecodeError(method) is { } error)
                _signals.Add(SignalKind.UnreadableAssembly, Where(method), "method body could not be read: " + error);
            else
                _readable.Add(method);
        }
    }

    private void ReadBody(MethodDefinition method)
    {
        var location = Where(method);
        var delegates = new List<MethodDefinition>();
        var handsDelegateToUi = false;
        var isModelType = BaseChain(method.DeclaringType).Any(GameApi.IsModelBase);
        var inModelLogic = isModelType && !method.IsConstructor;

        foreach (var instruction in method.Body.Instructions)
        {
            var isPointer = instruction.OpCode == OpCodes.Ldftn || instruction.OpCode == OpCodes.Ldvirtftn;
            var isFieldStore = instruction.OpCode == OpCodes.Stfld || instruction.OpCode == OpCodes.Stsfld;
            switch (instruction.Operand)
            {
                case MethodReference callee when isPointer:
                    if (Resolve(callee) is { } pointed)
                    {
                        _graph.AddEdge(method, pointed);
                        delegates.Add(pointed);
                    }
                    else
                    {
                        // A delegate to a game method (a method group) can run it, so it counts as a call to it.
                        RecordOutsideCall(method, location, callee, isNew: false, inModelLogic);
                    }
                    break;

                case MethodReference callee:
                    handsDelegateToUi |= ReadCall(method, location, instruction, callee, inModelLogic);
                    break;

                case FieldReference field when isFieldStore:
                    ReadFieldStore(method, location, field, inModelLogic);
                    break;
            }
        }

        if (handsDelegateToUi)
            foreach (var target in delegates) _uiRoots.Add(target);
    }

    /// <summary>
    /// One call: an edge for the mod's own methods, or a classified game or library call. Returns true when the call
    /// hands delegates to a dialog, menu or popup, so the delegates made in this method are UI roots.
    /// </summary>
    private bool ReadCall(MethodDefinition method, string location, Instruction instruction, MethodReference callee, bool inModelLogic)
    {
        if (Resolve(callee) is { } own)
        {
            _graph.AddCall(method, own);
            return false;
        }
        var type = callee.DeclaringType.GetElementType().FullName;
        if (GameApi.IsKeyRead(type, callee.Name)) _uiRoots.Add(method);
        if (!IsBaseCall(method, instruction, callee))
            RecordOutsideCall(method, location, callee, isNew: instruction.OpCode == OpCodes.Newobj, inModelLogic);
        return GameApi.IsUiCallbackSink(type, callee.Name);
    }

    /// <summary>Classifies a game or library call (or a delegate to one) and records what it means.</summary>
    private void RecordOutsideCall(MethodDefinition method, string location, MethodReference callee, bool isNew, bool inModelLogic)
    {
        if (CallClassifier.Classify(isNew, callee, inModelLogic) is { } call)
            Record(method, new Signal(call.Kind, location, call.Detail), call.Use);
    }

    /// <summary>A direct write to a game field (bypassing the game's own methods), or a model writing its own cache field.</summary>
    private void ReadFieldStore(MethodDefinition method, string location, FieldReference field, bool inModelLogic)
    {
        var owner = field.DeclaringType.GetElementType().FullName;
        var ownField = CecilSafe.Resolve(field.DeclaringType) is { } fieldType && _typeSet.Contains(fieldType);
        if (ownField)
        {
            if (inModelLogic) _signals.Add(SignalKind.ModelCache, location, $"model writes field {field.Name} outside its constructor");
        }
        else if (GameApi.IsGameStateOrBattleNamespace(GameApi.NamespaceOf(owner)))
        {
            Record(method, new Signal(SignalKind.FieldWrite, location, GameApi.MemberKey(owner, field.Name)), CallUse.Write);
        }
    }

    /// <summary>Calls into Windows' own DLLs (file reads, window handles) are not game code; any other DllImport is.</summary>
    private void ReadNativeImports()
    {
        foreach (var method in _methods.Where(m => m.IsPInvokeImpl))
        {
            var library = method.PInvokeInfo?.Module?.Name ?? "?";
            var kind = GameApi.IsWindowsLibrary(library) ? SignalKind.SystemInterop : SignalKind.Native;
            _signals.Add(kind, Where(method), "DllImport " + library);
        }
    }

    /// <summary>
    /// Follows every UI root (view models, UI patches, dialog and menu callbacks, hotkeys) through the mod's calls and
    /// reports each game write it reaches, with the chain of methods from the root to the write.
    /// </summary>
    private void TraceUiWrites()
    {
        var parent = _graph.Walk(_uiRoots);
        foreach (var (method, writes) in _writes)
        {
            if (!parent.ContainsKey(method)) continue;
            var path = new List<string>();
            for (MethodDefinition? step = method; step != null; step = parent[step]) path.Insert(0, Where(step));
            foreach (var write in writes)
                _signals.Add(new Signal(SignalKind.ClientInitiatedWrite, path[0], write.Detail, path));
        }
    }

    /// <summary>
    /// Reading MainHero is fine on the player's own PC but not in code that also runs on the server, so a read is left
    /// out only when UI roots reach it and no game entry point does. A delegate counts as reached by the method that makes
    /// it (see the README: a dialog callback can't be told apart from an event listener made in the same method).
    /// </summary>
    private void ReportServerPlayerReads()
    {
        var serverReached = _graph.Reach(GameEntryPoints());
        var uiReached = _graph.Reach(_uiRoots);
        foreach (var (method, reads) in _playerReads)
        {
            var uiOnly = uiReached.Contains(method) && !serverReached.Contains(method);
            if (!uiOnly)
                foreach (var read in reads) _signals.Add(read);
        }
    }

    /// <summary>
    /// Mod methods the game can call: every override and every Harmony patch method (the game runs them whether or not
    /// mod code also calls them), and every other method no mod method calls. UI roots are left out.
    /// </summary>
    private IEnumerable<MethodDefinition> GameEntryPoints()
    {
        var calledByMod = _graph.Called();
        return _methods.Where(m =>
        {
            var gameCanCall = IsOverride(m) || _patchMethods.Contains(m) || !calledByMod.Contains(m);
            return gameCanCall && !_uiRoots.Contains(m);
        });
    }

    /// <summary>
    /// base.X() from an override X: a non virtual call to the same method on a game type in the caller's base chain. It
    /// runs the game's own default for the hook the mod overrides, so it isn't a write of the mod's own.
    /// </summary>
    private bool IsBaseCall(MethodDefinition caller, Instruction instruction, MethodReference callee)
    {
        var sameMethod = instruction.OpCode == OpCodes.Call && callee.Name == caller.Name && IsOverride(caller);
        return sameMethod && BaseChain(caller.DeclaringType).Contains(callee.DeclaringType.GetElementType().FullName);
    }

    /// <summary>A virtual method that overrides one from a base type (not a new virtual slot of its own).</summary>
    private static bool IsOverride(MethodDefinition method) => method.IsVirtual && !method.IsNewSlot;

    private void Record(MethodDefinition method, Signal signal, CallUse use)
    {
        switch (use)
        {
            case CallUse.Write:
                _signals.Add(signal);
                AddTo(_writes, method, signal);
                break;
            case CallUse.PlayerRead:
                AddTo(_playerReads, method, signal);
                break;
            default:
                _signals.Add(signal);
                break;
        }
    }

    private static void AddTo(Dictionary<MethodDefinition, List<Signal>> map, MethodDefinition method, Signal signal)
    {
        if (!map.TryGetValue(method, out var list)) map[method] = list = new List<Signal>();
        list.Add(signal);
    }

    /// <summary>The mod's own method a reference points to, or null for a game or library method.</summary>
    private MethodDefinition? Resolve(MethodReference reference) =>
        CecilSafe.Resolve(reference) is { } resolved && _methods.Contains(resolved) ? resolved : null;

    /// <summary>The base type names of a type, nearest first, as far as they can be resolved.</summary>
    private IReadOnlyList<string> BaseChain(TypeDefinition type)
    {
        if (_bases.TryGetValue(type, out var cached)) return cached;
        var chain = type.BaseType == null
            ? new List<string>()
            : CecilSafe.SelfAndBases(type.BaseType).Select(t => t.Name).ToList();
        return _bases[type] = chain;
    }

    private static string Where(MethodDefinition method) => GameApi.MemberKey(method.DeclaringType.FullName, method.Name);

    /// <summary>Signals without duplicates, in the order found.</summary>
    private sealed class SignalSet
    {
        private readonly List<Signal> _list = new();
        private readonly HashSet<(SignalKind, string, string)> _seen = new();

        internal void Add(SignalKind kind, string location, string detail) => Add(new Signal(kind, location, detail));

        internal void Add(Signal signal)
        {
            if (_seen.Add((signal.Kind, signal.Location, signal.Detail))) _list.Add(signal);
        }

        internal List<Signal> ToList() => _list.ToList();
    }
}
