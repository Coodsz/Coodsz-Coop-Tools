using Mono.Cecil;

namespace CoopCompatScan;

/// <summary>
/// The game methods Coop itself patches, read from Coop's assemblies. A mod patching the same method has to agree with
/// Coop on order, and a mod prefix that can skip the original can also skip Coop's sync.
/// </summary>
public sealed class CoopCatalogue
{
    /// <summary>
    /// Namespaces only Coop uses, for when no Coop assemblies were read. Coop's Common and Missions namespaces are
    /// left out here because other mods use those names too; with Coop read, its own type list decides.
    /// </summary>
    private static readonly string[] CoopOnlyNamespaces = { "GameInterface", "Coop" };

    private readonly HashSet<string> _patched;
    private readonly HashSet<string> _coopTypes;

    /// <summary>A catalogue from patched methods (DeclaringType::Name), Coop's type names, and what was read.</summary>
    public CoopCatalogue(IEnumerable<string> patchedMethods, IEnumerable<string> coopTypes, string version,
        int unresolvedPatches, int unreadableBodies)
    {
        _patched = new HashSet<string>(patchedMethods, StringComparer.Ordinal);
        _coopTypes = new HashSet<string>(coopTypes, StringComparer.Ordinal);
        Version = version;
        UnresolvedPatches = unresolvedPatches;
        UnreadableBodies = unreadableBodies;
    }

    /// <summary>A catalogue that knows only which methods Coop patches (for tests and quick checks).</summary>
    public static CoopCatalogue FromPatches(params string[] patchedMethods) =>
        new(patchedMethods, Array.Empty<string>(), string.Empty, 0, 0);

    /// <summary>Coop's version from its SubModule.xml, or empty when it was built from a list.</summary>
    public string Version { get; }

    /// <summary>How many methods Coop patches.</summary>
    public int Count => _patched.Count;

    /// <summary>Coop patches whose target the scan could not read (they are left out of the catalogue).</summary>
    public int UnresolvedPatches { get; }

    /// <summary>Coop methods whose body couldn't be decoded, so any patch they apply is unknown too.</summary>
    public int UnreadableBodies { get; }

    /// <summary>DLLs named in the Coop manifest but absent from its client bin.</summary>
    internal IReadOnlyList<string> MissingDeclaredAssemblies { get; private init; } = Array.Empty<string>();

    /// <summary>True when Coop patches this method.</summary>
    public bool Patches(string targetKey) => _patched.Contains(targetKey);

    /// <summary>The catalogue used when Coop wasn't read: no patches, and Coop's types told apart by namespace only.</summary>
    public static CoopCatalogue None { get; } = FromPatches();

    /// <summary>
    /// True when the type belongs to Coop: one of the types read from Coop's assemblies, or, when none were read, a type
    /// in a namespace only Coop uses.
    /// </summary>
    public bool OwnsType(string fullName)
    {
        if (_coopTypes.Count > 0) return _coopTypes.Contains(fullName);
        return CoopOnlyNamespaces.Any(ns => fullName.StartsWith(ns + ".", StringComparison.Ordinal));
    }

    /// <summary>
    /// Coop's own DLLs in its bin folder (GameInterface, Common, Coop, Coop.Core, Coop.Naval, Coop.Steam, Missions,
    /// Missions.Naval), as opposed to the libraries it ships next to them (MonoMod, NAudio, Serilog and so on).
    /// </summary>
    private static bool IsCoopAssembly(string fileName) =>
        string.Equals(fileName, "GameInterface.dll", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(fileName, "Common.dll", StringComparison.OrdinalIgnoreCase) ||
        fileName.StartsWith("Coop.", StringComparison.OrdinalIgnoreCase) ||
        fileName.StartsWith("Missions.", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Reads the catalogue from a Coop module folder (Modules\Coop): every Coop DLL in its bin folder, Missions.dll
    /// included, for both its patches and its type names. Native DLLs are skipped.
    /// </summary>
    /// <param name="coopModuleFolder">Modules\Coop.</param>
    /// <param name="gameBinFolders">The game's bin folders, so Coop patches that look their target up on a game type can be read.</param>
    public static CoopCatalogue FromModule(string coopModuleFolder, IReadOnlyList<string> gameBinFolders)
    {
        var bin = ModScanner.ClientBinOf(coopModuleFolder);
        var subModule = Path.Combine(coopModuleFolder, "SubModule.xml");
        if (!Directory.Exists(bin))
            throw MissingBinError(bin, subModule);

        var manifest = File.Exists(subModule) ? SubModuleXml.Read(subModule) : null;
        var dlls = Directory.GetFiles(bin, "*.dll");
        var present = dlls.Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = manifest?.DeclaredDlls.Where(name => !present.Contains(name)).ToArray() ?? Array.Empty<string>();

        using var resolver = new ScanResolver();
        CecilSafe.AddSearchFolders(resolver, new[] { bin }.Concat(gameBinFolders));
        var keys = new List<string>();
        var types = new List<string>();
        var unresolved = 0;
        var unreadableBodies = 0;
        foreach (var path in dlls.Where(p => IsCoopAssembly(Path.GetFileName(p))))
        {
            var read = CecilSafe.Read(path, resolver);
            if (read.Native) continue; // a native DLL holds no Coop types
            using var assembly = read.Assembly
                ?? throw new InvalidDataException($"Coop's {Path.GetFileName(path)} could not be read: {read.Failure}");
            var assemblyTypes = assembly.Modules.SelectMany(m => m.GetTypes()).ToList();
            types.AddRange(assemblyTypes.Select(t => t.FullName));
            // A Coop method whose body can't be decoded may hold patches the catalogue can't read; it is counted on its own.
            var methods = assemblyTypes.SelectMany(t => t.Methods).ToList();
            var readable = methods.Where(CecilSafe.HasReadableBody).ToHashSet();
            unreadableBodies += methods.Count(m => m.HasBody) - readable.Count;
            foreach (var patch in HarmonyPatches.Read(assemblyTypes, readable.Contains))
            {
                if (patch.TargetKey is null) unresolved++;
                else keys.Add(patch.TargetKey);
            }
        }

        if (keys.Count == 0)
            throw new InvalidDataException($"No Coop patches found in {bin}; is this a Coop module folder?" + MissingFilesDetail(missing));
        return new CoopCatalogue(keys, types, manifest?.Version ?? string.Empty, unresolved, unreadableBodies)
        {
            MissingDeclaredAssemblies = missing,
        };
    }

    private static DirectoryNotFoundException MissingBinError(string bin, string subModule)
    {
        var message = $"No Coop bin folder at {bin}.";
        try
        {
            var declared = File.Exists(subModule) ? SubModuleXml.Read(subModule).DeclaredDlls : Array.Empty<string>();
            return new DirectoryNotFoundException(message + MissingFilesDetail(declared));
        }
        catch (Exception e) when (ModScanner.IsReadFailure(e))
        {
            return new DirectoryNotFoundException(message + " Coop's SubModule.xml could not be read. " + e.Message, e);
        }
    }

    internal static string MissingFilesDetail(IReadOnlyList<string> missing) =>
        missing.Count == 0 ? string.Empty : " Missing Coop files: " + string.Join(", ", missing) + ".";
}
