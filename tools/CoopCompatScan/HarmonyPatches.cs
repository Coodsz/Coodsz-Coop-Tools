using Mono.Cecil;
using Mono.Cecil.Cil;

namespace CoopCompatScan;

/// <summary>Which slot a Harmony patch method runs in.</summary>
internal enum PatchRole
{
    Prefix,
    Postfix,
    Transpiler,
    Finalizer,
    Unknown,
}

/// <summary>
/// One Harmony patch found in an assembly: the method it targets and the patch method that runs.
/// </summary>
/// <param name="TargetKey">The patched method as DeclaringType::Name, or null when the scan could not tell.</param>
/// <param name="PatchMethod">The mod method that runs as the patch, or null when the scan could not tell.</param>
/// <param name="Role">The slot the patch runs in.</param>
/// <param name="Location">Where the patch was declared, as Type or Type::Method.</param>
internal sealed record HarmonyPatch(string? TargetKey, MethodDefinition? PatchMethod, PatchRole Role, string Location)
{
    /// <summary>
    /// True for a prefix that can stop the original (and Coop's own prefixes) from running: one that returns bool, or a
    /// prefix whose method the scan could not see. Unknown roles count too, so nothing unclear is called harmless.
    /// </summary>
    internal bool SkipsOriginal
    {
        get
        {
            if (Role == PatchRole.Unknown) return true;
            if (Role != PatchRole.Prefix) return false;
            return PatchMethod is null || PatchMethod.ReturnType.FullName == "System.Boolean";
        }
    }

    /// <summary>
    /// True when the patch can replace what the target does: a prefix that can skip it, a transpiler, or an unknown role.
    /// A void prefix, a postfix or a finalizer still lets the original run.
    /// </summary>
    internal bool CanReplace => SkipsOriginal || Role == PatchRole.Transpiler;
}

/// <summary>
/// Reads Harmony patches from attributes ([HarmonyPatch], TargetMethod) and from Harmony.Patch calls. Used on mods and on
/// Coop's own assemblies, so both sides are read the same way.
/// </summary>
internal static class HarmonyPatches
{
    /// <summary>Harmony.Patch argument slots after the instance and the original: prefix, postfix, transpiler, finalizer.</summary>
    private static readonly PatchRole[] ManualSlots = { PatchRole.Prefix, PatchRole.Postfix, PatchRole.Transpiler, PatchRole.Finalizer };

    /// <summary>
    /// Every patch declared by the given types. Only methods <paramref name="isReadable"/> accepts (a body that decodes)
    /// are read; the caller reports the others, so this pass skips them without a second report.
    /// </summary>
    internal static List<HarmonyPatch> Read(IEnumerable<TypeDefinition> types, Func<MethodDefinition, bool> isReadable)
    {
        var typeList = types.ToList();
        var methodsByKey = PatchMethodsByKey(typeList);
        var patches = new List<HarmonyPatch>();
        foreach (var type in typeList)
        {
            ReadAttributePatches(type, isReadable, patches);
            foreach (var method in type.Methods.Where(isReadable))
                ReadManualPatches(method, methodsByKey, patches);
        }
        return patches;
    }

    /// <summary>
    /// Methods by Type::Name, for finding the patch method a HarmonyMethod names. A client and a server build of one DLL
    /// can hold different methods under the same name, so each name keeps every candidate and the lookup prefers the
    /// patching code's own DLL.
    /// </summary>
    private static ILookup<string, MethodDefinition> PatchMethodsByKey(IEnumerable<TypeDefinition> types) =>
        types.SelectMany(t => t.Methods).ToLookup(m => IlValues.Key(m.DeclaringType, m.Name), StringComparer.Ordinal);

    /// <summary>
    /// The patch method Harmony gets for a key: from the caller's own DLL, then its bin folder, then anywhere. The first
    /// tier with candidates decides; more than one candidate there is unknown (null).
    /// </summary>
    private static MethodDefinition? FindPatchMethod(string? key, ILookup<string, MethodDefinition> methodsByKey, ModuleDefinition caller)
    {
        if (key == null) return null;
        var candidates = methodsByKey[key].ToList();
        var tiers = new[]
        {
            candidates.Where(m => m.Module == caller).ToList(),
            candidates.Where(m => SameFolder(m.Module, caller)).ToList(),
            candidates,
        };
        var tier = tiers.FirstOrDefault(t => t.Count > 0);
        return tier is { Count: 1 } ? tier[0] : null;
    }

    private static bool SameFolder(ModuleDefinition a, ModuleDefinition b) =>
        string.Equals(Path.GetDirectoryName(a.FileName), Path.GetDirectoryName(b.FileName), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Harmony merges the class attribute into each patch method on its own, so every patch method gets its own target:
    /// its own [HarmonyPatch] on top of the class one, else the class TargetMethod, else the class attribute alone.
    /// </summary>
    private static void ReadAttributePatches(TypeDefinition type, Func<MethodDefinition, bool> isReadable, List<HarmonyPatch> patches)
    {
        var classAttributes = type.CustomAttributes.Where(IsHarmonyPatchAttribute).ToList();
        var classParts = classAttributes.Aggregate(default(TargetParts), (parts, attribute) => parts.Merge(Parse(attribute)));
        var patchMethods = type.Methods
            .Select(m => (Method: m, Role: RoleOf(m), Own: m.CustomAttributes.Where(IsHarmonyPatchAttribute).Select(Parse).ToList()))
            .Where(p => p.Role != null || p.Own.Count > 0)
            .ToList();
        if (classAttributes.Count == 0 && patchMethods.All(p => p.Own.Count == 0)) return;

        var providerKeys = TargetMethodKeys(type, isReadable);
        if (patchMethods.Count == 0)
        {
            foreach (var key in providerKeys ?? new List<string?> { classParts.Key })
                patches.Add(new HarmonyPatch(key, null, PatchRole.Unknown, type.FullName));
            return;
        }

        foreach (var (method, role, own) in patchMethods)
        {
            var parts = own.Aggregate(classParts, (current, next) => current.Merge(next));
            var ownTarget = own.Any(p => p.Method != null);
            var keys = !ownTarget && providerKeys != null ? providerKeys : new List<string?> { parts.Key };
            foreach (var key in keys)
                patches.Add(new HarmonyPatch(key, method, role ?? PatchRole.Unknown, GameApi.MemberKey(type.FullName, method.Name)));
        }
    }

    /// <summary>
    /// The targets a TargetMethod returns, read from its return values; null when the class has no target provider.
    /// A return the tracker can't name adds a null (unresolved) entry. A TargetMethods list is always unresolved.
    /// </summary>
    private static List<string?>? TargetMethodKeys(TypeDefinition type, Func<MethodDefinition, bool> isReadable)
    {
        // Harmony tries the list provider first, then the single one.
        if (FindProvider(type, GameApi.HarmonyTargetMethodsAttribute, "TargetMethods") != null)
            return new List<string?> { null };
        var provider = FindProvider(type, GameApi.HarmonyTargetMethodAttribute, "TargetMethod");
        if (provider == null) return null;
        if (!isReadable(provider)) return new List<string?> { null };

        var keys = new List<string?>();
        keys.AddRange(IlValues.ReturnedValues(provider).Select(IlValues.MethodKey));
        if (keys.Count == 0) keys.Add(null);
        return keys.Distinct().ToList();
    }

    /// <summary>A static target provider the way Harmony finds it: the one with the attribute, else the one with the name.</summary>
    private static MethodDefinition? FindProvider(TypeDefinition type, string attribute, string name)
    {
        var statics = type.Methods.Where(m => m.IsStatic).ToList();
        return statics.FirstOrDefault(m => m.CustomAttributes.Any(a => a.AttributeType.FullName == attribute)) ??
               statics.FirstOrDefault(m => m.Name == name);
    }

    /// <summary>
    /// harmony.Patch(original, prefix, postfix, transpiler, finalizer) and BUTR's TryPatch, read from their arguments.
    /// Patch calls the scan can't read that way (PatchProcessor.Patch, PatchCategory) are unresolved patches.
    /// </summary>
    private static void ReadManualPatches(MethodDefinition method, ILookup<string, MethodDefinition> methodsByKey,
        List<HarmonyPatch> patches)
    {
        var location = GameApi.MemberKey(method.DeclaringType.FullName, method.Name);
        // HarmonyMethod.method is public: a method that writes it can swap the hook after it was built, so no hook built
        // in this method is trusted. Its other fields (priority, before, after) don't change which method runs.
        var hooksRewritten = method.Body.Instructions.Any(i =>
            i.OpCode.Code is Code.Stfld &&
            i.Operand is FieldReference { Name: "method", DeclaringType.FullName: "HarmonyLib.HarmonyMethod" });
        IlValues.ForEachCall(method, call =>
        {
            var type = call.Method.DeclaringType.GetElementType().FullName;
            if (GameApi.IsOpaquePatchCall(type, call.Method.Name))
            {
                patches.Add(new HarmonyPatch(null, null, PatchRole.Unknown, location));
                return;
            }
            if (!GameApi.IsPatchCall(type, call.Method.Name) || call.Arguments.Count < 2) return;
            var target = IlValues.MethodKey(call.Arguments[1]);
            var any = false;
            for (var slot = 0; slot + 2 < call.Arguments.Count; slot++)
            {
                var value = call.Arguments[slot + 2];
                if (value is NullValue) continue;
                any = true;
                var role = slot < ManualSlots.Length ? ManualSlots[slot] : PatchRole.Unknown;
                var patchMethod = hooksRewritten ? null : FindPatchMethod(IlValues.MethodKey(value), methodsByKey, method.Module);
                patches.Add(new HarmonyPatch(target, patchMethod, role, location));
            }
            if (!any) patches.Add(new HarmonyPatch(target, null, PatchRole.Unknown, location));
        });
    }

    private static bool IsHarmonyPatchAttribute(CustomAttribute attribute) =>
        attribute.AttributeType.FullName == GameApi.HarmonyPatchAttribute;

    /// <summary>The slot a patch method runs in, from its name or its Harmony role attribute; null for other methods.</summary>
    private static PatchRole? RoleOf(MethodDefinition method)
    {
        if (!method.IsStatic) return null;
        foreach (var attribute in method.CustomAttributes.Select(a => a.AttributeType.FullName))
        {
            switch (attribute)
            {
                case GameApi.HarmonyPrefixAttribute: return PatchRole.Prefix;
                case GameApi.HarmonyPostfixAttribute: return PatchRole.Postfix;
                case GameApi.HarmonyTranspilerAttribute: return PatchRole.Transpiler;
                case GameApi.HarmonyFinalizerAttribute: return PatchRole.Finalizer;
            }
        }
        return method.Name switch
        {
            "Prefix" => PatchRole.Prefix,
            "Postfix" => PatchRole.Postfix,
            "Transpiler" => PatchRole.Transpiler,
            "Finalizer" => PatchRole.Finalizer,
            _ => null,
        };
    }

    /// <summary>The type, method name and member kind one [HarmonyPatch] attribute gives.</summary>
    private static TargetParts Parse(CustomAttribute attribute)
    {
        var parts = default(TargetParts);
        var strings = new List<string>();
        // Decoding the arguments needs Harmony's own types (MethodType is an enum); without them on the search path the
        // attribute can't be read, so its target stays unknown instead of stopping the scan.
        if (CecilSafe.Arguments(attribute) is not { } arguments) return parts with { Unreadable = true };
        foreach (var argument in arguments)
        {
            switch (argument.Value)
            {
                case TypeReference type:
                    parts = parts with { Type = type.GetElementType().FullName };
                    break;
                case string text:
                    strings.Add(text);
                    break;
                default:
                    if (argument.Type.FullName == "HarmonyLib.MethodType" && argument.Value is int kind)
                        parts = parts with { Kind = (MethodKind)kind };
                    break;
            }
        }

        // (string typeName, string methodName) or (Type, string methodName) or (string methodName).
        if (strings.Count >= 2 && parts.Type == null)
            parts = parts with { Type = IlValues.CecilTypeName(strings[0]), Method = strings[1] };
        else if (strings.Count >= 1)
            parts = parts with { Method = strings[0] };
        return parts;
    }

    /// <summary>Target pieces collected from a class attribute and the method attributes under it.</summary>
    /// <param name="Unreadable">True when an attribute's arguments couldn't be decoded, so the target is unknown.</param>
    private readonly record struct TargetParts(string? Type, string? Method, MethodKind? Kind, bool Unreadable = false)
    {
        /// <summary>
        /// Later attributes fill in or replace what earlier ones left out. A MethodType given on purpose (Normal too)
        /// replaces the class one; only a missing one keeps it. One unreadable attribute makes the whole target unknown.
        /// </summary>
        internal TargetParts Merge(TargetParts other) =>
            new(other.Type ?? Type, other.Method ?? Method, other.Kind ?? Kind, Unreadable || other.Unreadable);

        /// <summary>
        /// DeclaringType::Name, using Harmony's MethodType for getters, setters and constructors. Enumerator and async
        /// targets patch a generated MoveNext the scan can't name, so they stay unresolved (null).
        /// </summary>
        internal string? Key
        {
            get
            {
                if (Type == null || Unreadable) return null;
                return (Kind ?? MethodKind.Normal) switch
                {
                    MethodKind.Normal when Method != null => GameApi.MemberKey(Type, Method),
                    MethodKind.Getter when Method != null => GameApi.MemberKey(Type, "get_" + Method),
                    MethodKind.Setter when Method != null => GameApi.MemberKey(Type, "set_" + Method),
                    MethodKind.Constructor => GameApi.MemberKey(Type, ".ctor"),
                    MethodKind.StaticConstructor => GameApi.MemberKey(Type, ".cctor"),
                    _ => null,
                };
            }
        }
    }

    /// <summary>
    /// Harmony's MethodType values, by number. Enumerator, Async and later values patch generated code the scan can't
    /// name, so any value past StaticConstructor leaves the target unresolved.
    /// </summary>
    private enum MethodKind
    {
        Normal = 0,
        Getter = 1,
        Setter = 2,
        Constructor = 3,
        StaticConstructor = 4,
    }
}
