using Mono.Cecil;

namespace CoopCompatScan;

/// <summary>
/// Cecil calls that can fail on a mod or game DLL, in one place: resolving a reference whose assembly isn't on the
/// search path, and decoding a method body (Cecil decodes bodies only when first read, so a damaged or obfuscated
/// body fails there, not when the DLL loads).
/// </summary>
internal static class CecilSafe
{
    /// <summary>The definition, or null when its assembly can't be found.</summary>
    internal static TypeDefinition? Resolve(TypeReference reference)
    {
        try
        {
            return reference.Resolve();
        }
        catch (AssemblyResolutionException)
        {
            return null;
        }
    }

    /// <summary>
    /// The definition, or null when it can't be found. Searches the declaring type and its bases like Cecil's own
    /// lookup, with Cecil's signature match at each level, but on the bounded <see cref="SelfAndBases"/> walk, so a
    /// base type loop in damaged metadata (even across DLLs) ends the search instead of spinning forever.
    /// </summary>
    internal static MethodDefinition? Resolve(MethodReference reference)
    {
        // A generic method instance wraps its method; when that is a definition already, there is nothing to look up.
        var element = reference.GetElementMethod();
        if (element is MethodDefinition definition) return definition;
        foreach (var (_, type) in SelfAndBases(element.DeclaringType))
        {
            if (type == null) return null;
            if (MetadataResolver.GetMethod(type.Methods, element) is { } method) return method;
        }
        return null;
    }

    /// <summary>
    /// An attribute's constructor arguments, or null when they can't be decoded: an enum argument whose assembly (such
    /// as Harmony's) isn't on the search path, or a malformed attribute blob.
    /// </summary>
    internal static IList<CustomAttributeArgument>? Arguments(CustomAttribute attribute)
    {
        try
        {
            return attribute.ConstructorArguments;
        }
        catch (Exception e) when (e is AssemblyResolutionException || IsDecodeFailure(e))
        {
            return null;
        }
    }

    /// <summary>
    /// True for the exceptions Cecil throws on damaged or unusual metadata or IL. Only used at Cecil calls, so a bug in
    /// the scan's own code (which can throw the same types) isn't hidden.
    /// </summary>
    internal static bool IsDecodeFailure(Exception e) =>
        e is BadImageFormatException or InvalidOperationException or ArgumentException or IndexOutOfRangeException or
            NotSupportedException;

    /// <summary>True when a DLL couldn't be read: missing, locked, not allowed, or a Cecil decode failure.</summary>
    internal static bool IsUnreadable(Exception e) => e is IOException or UnauthorizedAccessException || IsDecodeFailure(e);

    /// <summary>
    /// The type and its base types, nearest first, ending before <paramref name="stopBefore"/> (never resolved) or after
    /// a type that doesn't resolve. A loop ends with a null definition. Types compare by definition, not name.
    /// </summary>
    internal static IEnumerable<(string Name, TypeDefinition? Definition)> SelfAndBases(TypeReference start,
        string? stopBefore = null)
    {
        var seen = new HashSet<TypeDefinition>();
        for (TypeReference? current = start; current != null;)
        {
            var name = current.GetElementType().FullName;
            if (name == stopBefore) yield break;
            var definition = Resolve(current);
            if (definition != null && !seen.Add(definition))
            {
                yield return (name, null);
                yield break;
            }
            yield return (name, definition);
            current = definition?.BaseType;
        }
    }

    /// <summary>Adds every folder that exists to the resolver's search path, in order.</summary>
    internal static void AddSearchFolders(BaseAssemblyResolver resolver, IEnumerable<string> folders)
    {
        foreach (var folder in folders.Where(Directory.Exists)) resolver.AddSearchDirectory(folder);
    }

    /// <summary>What reading a DLL gave: exactly one of a managed assembly, a native DLL, or why it couldn't be read.</summary>
    internal sealed record AssemblyRead
    {
        private AssemblyRead(AssemblyDefinition? assembly, bool native, string? failure) =>
            (Assembly, Native, Failure) = (assembly, native, failure);

        internal AssemblyDefinition? Assembly { get; }

        internal bool Native { get; }

        internal string? Failure { get; }

        internal static AssemblyRead Managed(AssemblyDefinition assembly) => new(assembly, false, null);

        internal static AssemblyRead NativeDll { get; } = new(null, true, null);

        internal static AssemblyRead Unreadable(string reason) => new(null, false, reason);
    }

    /// <summary>
    /// Reads a DLL into memory and checks all of its metadata right away (see <see cref="ReadAndCheckMetadata"/>). A file
    /// Cecil can't open is native only when it is a valid PE image without a .NET header; anything else is unreadable.
    /// Its type lookups go through the resolver's bounded one (<see cref="ScanResolver.Metadata"/>).
    /// </summary>
    internal static AssemblyRead Read(string path, ScanResolver resolver)
    {
        AssemblyDefinition? assembly = null;
        try
        {
            assembly = AssemblyDefinition.ReadAssembly(path,
                new ReaderParameters { AssemblyResolver = resolver, MetadataResolver = resolver.Metadata, InMemory = true });
            ReadAndCheckMetadata(assembly);
            return AssemblyRead.Managed(assembly);
        }
        catch (BadImageFormatException e) when (assembly == null)
        {
            return IsNativeImage(path) ? AssemblyRead.NativeDll : AssemblyRead.Unreadable(e.Message);
        }
        catch (Exception e) when (IsUnreadable(e))
        {
            assembly?.Dispose();
            return AssemblyRead.Unreadable(e.Message);
        }
    }

    /// <summary>
    /// True only for a PE image whose headers read cleanly and that has no .NET (CLR) header. A COFF object file reads
    /// cleanly too but has no PE (optional) header, and Windows can't load it, so it isn't one.
    /// </summary>
    private static bool IsNativeImage(string path)
    {
        try
        {
            using var pe = new System.Reflection.PortableExecutable.PEReader(File.OpenRead(path));
            return pe.PEHeaders.PEHeader != null && pe.PEHeaders.CorHeader == null;
        }
        catch (Exception e) when (IsUnreadable(e))
        {
            return false;
        }
    }

    /// <summary>
    /// Touches every type and member signature so Cecil reads them now, where a damaged one is caught, and not in the
    /// middle of the scan (Cecil reads them only when first used); bodies are decoded later, one by one. Throws
    /// BadImageFormatException for a base type loop inside the DLL, and for an assembly split over several module
    /// files: Cecil reads the extra ones with its own unbounded type lookup, and no Bannerlord mod ships them.
    /// </summary>
    internal static void ReadAndCheckMetadata(AssemblyDefinition assembly)
    {
        if (assembly.Modules.Count > 1) throw new BadImageFormatException($"{assembly.Name.Name} is split over several module files");
        foreach (var module in assembly.Modules)
            _ = (module.ExportedTypes.Count, module.AssemblyReferences.Count, module.ModuleReferences.Count);
        foreach (var type in assembly.Modules.SelectMany(m => m.GetTypes()))
        {
            _ = type.BaseType;
            _ = type.Interfaces.Sum(i => i.CustomAttributes.Count);
            _ = type.CustomAttributes.Count;
            _ = type.GenericParameters.Sum(g => g.Constraints.Count);
            foreach (var method in type.Methods)
            {
                _ = method.ReturnType;
                _ = method.MethodReturnType.CustomAttributes.Count;
                _ = method.Parameters.Sum(p => p.CustomAttributes.Count);
                _ = method.CustomAttributes.Count;
                _ = method.GenericParameters.Sum(g => g.Constraints.Count);
                _ = method.Overrides.Count;
                _ = method.SecurityDeclarations.Count;
                // PInvokeInfo is null for a P/Invoke method with no ImplMap row (C++/CLI DLLs ship those).
                if (method.HasPInvokeInfo) _ = method.PInvokeInfo?.Module?.Name;
            }
            foreach (var field in type.Fields) _ = field.FieldType;
            foreach (var property in type.Properties)
                _ = (property.PropertyType, property.GetMethod, property.SetMethod, property.OtherMethods.Count, property.Parameters.Count);
            foreach (var @event in type.Events) _ = (@event.EventType, @event.AddMethod, @event.RemoveMethod, @event.InvokeMethod);
            if (HasLocalBaseLoop(type)) throw new BadImageFormatException($"{type.FullName} has a base type loop");
        }
    }

    /// <summary>
    /// True when following base types defined in the same DLL comes back to a type already seen. Bases in other DLLs
    /// aren't followed here, so no other assembly is loaded while this one is still being read.
    /// </summary>
    private static bool HasLocalBaseLoop(TypeDefinition type)
    {
        var seen = new HashSet<TypeDefinition>();
        for (TypeDefinition? current = type; current != null; current = current.BaseType as TypeDefinition)
            if (!seen.Add(current)) return true;
        return false;
    }

    /// <summary>
    /// True for a decode failure thrown inside Cecil's own code (the first frame outside the .NET libraries is Cecil's),
    /// so a lazy metadata read the eager read missed is caught, while the same exception types from the scan's own code
    /// still surface as bugs.
    /// </summary>
    internal static bool IsThrownByCecil(Exception e)
    {
        if (!IsDecodeFailure(e)) return false;
        var thrower = new System.Diagnostics.StackTrace(e).GetFrames()
            .Select(f => f.GetMethod()?.DeclaringType?.Assembly)
            .FirstOrDefault(a => a != null && a.GetName().Name?.StartsWith("System", StringComparison.Ordinal) != true);
        return thrower == typeof(AssemblyDefinition).Assembly;
    }

    /// <summary>True when the method has a body and it can be decoded.</summary>
    internal static bool HasReadableBody(MethodDefinition method) => method.HasBody && DecodeError(method) == null;

    /// <summary>
    /// Decodes the method's body so later reads can't fail. Returns the reason when it can't be decoded, else null.
    /// </summary>
    internal static string? DecodeError(MethodDefinition method)
    {
        try
        {
            _ = method.Body.Instructions.Count;
            _ = method.Body.ExceptionHandlers.Count;
            return null;
        }
        catch (Exception e) when (IsDecodeFailure(e))
        {
            return e.Message;
        }
    }
}
