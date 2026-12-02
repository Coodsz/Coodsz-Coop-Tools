using Mono.Cecil;

namespace CoopCompatScan;

/// <summary>What kind of member a reflection lookup asks for.</summary>
internal enum MemberKind
{
    Method,
    Getter,
    Setter,
}

/// <summary>Whether a reflection lookup searches only the named type or its base types too.</summary>
internal enum LookupScope
{
    DeclaredOnly,
    WithBases,
}

/// <summary>
/// Finds the type that actually declares a member a reflection lookup names, the way Harmony's AccessTools does. A
/// patch on a method a subclass only inherits really patches the base class's method, so the key must name the base.
/// The scan doesn't follow parameter types or binding flags, so it only answers when the name alone settles it.
/// </summary>
internal static class MemberLookup
{
    /// <summary>
    /// The type declaring the member, or null when unsettled. Searching base types needs one member of that name in the
    /// whole resolved chain (overloads depend on parameter types); a declared only lookup trusts the named type.
    /// </summary>
    internal static string? DeclaringType(TypeValue owner, string name, MemberKind kind, LookupScope scope)
    {
        if (scope == LookupScope.DeclaredOnly)
        {
            var named = CecilSafe.Resolve(owner.Reference);
            if (named == null) return owner.FullName;
            return Count(named, name, kind) > 0 ? owner.FullName : null;
        }
        var chain = Chain(owner.Reference);
        if (chain == null) return null;
        var total = chain.Sum(t => Count(t, name, kind));
        return total == 1 ? chain.First(t => Count(t, name, kind) > 0).FullName : null;
    }

    /// <summary>
    /// Where a constructor lookup with no parameter types lands: the named type when it declares a parameterless one of
    /// that kind, else null (Harmony would search on or fail). An unresolvable type is trusted for the declared form only.
    /// </summary>
    internal static string? ConstructorOwner(TypeValue owner, bool isStatic, LookupScope scope)
    {
        var definition = CecilSafe.Resolve(owner.Reference);
        if (definition == null) return scope == LookupScope.DeclaredOnly ? owner.FullName : null;
        var declares = definition.Methods.Any(m => m.IsConstructor && m.IsStatic == isStatic && m.Parameters.Count == 0);
        return declares ? owner.FullName : null;
    }

    /// <summary>The resolved type and its base types up to System.Object, or null when one of them didn't resolve.</summary>
    private static List<TypeDefinition>? Chain(TypeReference start)
    {
        var chain = new List<TypeDefinition>();
        foreach (var (_, definition) in CecilSafe.SelfAndBases(start, stopBefore: "System.Object"))
        {
            if (definition == null) return null;
            chain.Add(definition);
        }
        return chain;
    }

    private static int Count(TypeDefinition type, string name, MemberKind kind) => kind switch
    {
        MemberKind.Method => type.Methods.Count(m => m.Name == name),
        MemberKind.Getter => type.Properties.Count(p => p.Name == name && p.GetMethod != null),
        _ => type.Properties.Count(p => p.Name == name && p.SetMethod != null),
    };
}
