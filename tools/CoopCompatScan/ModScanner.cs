using System.Security.Cryptography;
using Mono.Cecil;

namespace CoopCompatScan;

/// <summary>A scanned DLL: its file name, SHA256 and whether it held managed code.</summary>
public sealed record ScannedFile(string Name, string Sha256, bool Managed);

/// <summary>The verdict for one mod, with the signals behind it.</summary>
public sealed record ScanReport(
    string ModuleId,
    string ModuleName,
    string ModuleVersion,
    Category Category,
    bool NeedsManualReview,
    IReadOnlyList<ScannedFile> Files,
    IReadOnlyList<string> SkippedFiles,
    IReadOnlyList<Signal> Signals,
    string CoopVersion,
    int CoopPatchedMethods)
{
    /// <summary>The verdict in one word: the category, or Unresolved when the scan couldn't follow code in a mod it would call safe.</summary>
    public string Verdict => IsUnresolved ? "Unresolved" : Category.ToString();

    internal bool IsUnresolved => NeedsManualReview && Category <= Category.SettingsSyncOnly;

    /// <summary>The signals that set the category, highest first, so a human checks those first.</summary>
    public IEnumerable<Signal> Reasons =>
        Signals.Where(s => s.Category == Category || s.Unresolved).OrderByDescending(s => s.Category ?? 0);
}

/// <summary>Scans a Bannerlord module folder (or loose assemblies) and decides its category.</summary>
public static class ModScanner
{
    /// <summary>DLL names that are shared libraries, not the mod's own code.</summary>
    private static readonly string[] LibraryPrefixes =
    {
        "0Harmony", "Bannerlord.Harmony", "Bannerlord.ButterLib", "Bannerlord.UIExtenderEx", "Bannerlord.ModuleManager",
        "Bannerlord.BUTR", "MCMv5", "MCM.", "Newtonsoft.", "System.", "Microsoft.", "TaleWorlds.", "Mono.", "MonoMod.", "protobuf-net",
        "Serilog", "Autofac", "LiteNetLib", "netstandard",
    };

    /// <summary>Scans one module folder (the one with SubModule.xml).</summary>
    public static ScanReport ScanModule(string moduleFolder, CoopCatalogue coop, IReadOnlyList<string> gameBinFolders)
    {
        var subModule = Path.Combine(moduleFolder, "SubModule.xml");
        if (!File.Exists(subModule))
            throw new FileNotFoundException($"No SubModule.xml in {moduleFolder}", subModule);
        var info = SubModuleXml.Read(subModule);

        // Client and server builds: a server only module (DedicatedServer.*) keeps its code in the server folder.
        var bins = BinFolders.Select(b => BinOf(moduleFolder, b)).Where(Directory.Exists).ToList();
        var loaded = new LoadedFiles(new(), new(), new(), new());
        var resolvers = new List<ScanResolver>();
        try
        {
            // One resolver per side, each owning that side's assemblies: a client and a server build of the same DLL
            // have the same identity, so a shared resolver would hand one side's copy to the other.
            foreach (var bin in bins)
            {
                var resolver = new ScanResolver();
                resolvers.Add(resolver);
                CecilSafe.AddSearchFolders(resolver, new[] { bin }.Concat(gameBinFolders));
                LoadAssemblies(Directory.GetFiles(bin, "*.dll").OrderBy(p => p, StringComparer.OrdinalIgnoreCase), resolver, loaded);
            }

            var extra = loaded.Signals.ToList();

            // A DLL the module says it loads but that isn't in any bin folder can't be read, so it can't be called safe.
            var present = bins.SelectMany(b => Directory.GetFiles(b, "*.dll")).Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var declared in info.DeclaredDlls.Where(d => !present.Contains(d) && !IsLibrary(d)))
                extra.Add(new Signal(SignalKind.MissingAssembly, declared, "named in SubModule.xml but not in the module's bin folders"));

            if (loaded.Files.Count == 0 && extra.Count == 0)
                extra.Add(new Signal(SignalKind.NoCode, info.Id, "no code of its own (data, XML or assets only)"));

            var signals = extra.Concat(Analyze(loaded.Assemblies, coop, info.Id)).ToList();
            signals.AddRange(RefusedDependencies(resolvers, signals));
            var (category, review) = Decide(signals);
            return new ScanReport(info.Id, info.Name, info.Version, category, review, loaded.Files, loaded.Skipped,
                signals, coop.Version, coop.Count);
        }
        finally
        {
            foreach (var resolver in resolvers) resolver.Dispose();
        }
    }

    /// <summary>
    /// The analyzer's signals for the module's DLLs. If Cecil itself fails on metadata the eager read didn't touch, the
    /// module gets one unresolved signal instead, so it is never called safe and the rest of the run goes on.
    /// </summary>
    internal static IReadOnlyList<Signal> Analyze(IEnumerable<AssemblyDefinition> assemblies, CoopCatalogue coop, string moduleId)
    {
        try
        {
            return Analyzer.Run(assemblies.SelectMany(a => a.Modules).SelectMany(m => m.GetTypes()), coop);
        }
        catch (Exception e) when (CecilSafe.IsThrownByCecil(e))
        {
            return new[] { new Signal(SignalKind.UnreadableAssembly, moduleId, "Cecil could not read part of the code: " + e.Message) };
        }
    }

    /// <summary>
    /// A DLL the mod's code uses that was found but couldn't be read: calls into it went unchecked (a read named game
    /// call can't have its body checked), so it needs a review, unlike a DLL that simply isn't on the search path. The
    /// same goes for a type whose lookup exceeded its depth limit.
    /// </summary>
    private static IEnumerable<Signal> RefusedDependencies(IReadOnlyList<ScanResolver> resolvers, IReadOnlyList<Signal> signals)
    {
        var flagged = signals.Where(s => s.Kind == SignalKind.UnreadableAssembly).Select(s => s.Location)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var refused = resolvers.SelectMany(r => r.Refused)
            .Distinct(StringComparer.OrdinalIgnoreCase).Where(dll => !flagged.Contains(dll))
            .Select(dll => new Signal(SignalKind.UnreadableAssembly, dll, "a dependency this mod uses could not be read, so calls into it weren't checked"));
        var depthLimited = resolvers.SelectMany(r => r.Metadata.DepthLimitedTypes).Distinct(StringComparer.Ordinal)
            .Select(type => new Signal(SignalKind.UnreadableAssembly, type, "the type lookup exceeded its depth limit, so code using this type wasn't checked"));
        return refused.Concat(depthLimited).ToList();
    }

    /// <summary>The DLLs read so far, the files that were skipped as shared libraries, and signals about the files.</summary>
    private sealed record LoadedFiles(List<AssemblyDefinition> Assemblies, List<ScannedFile> Files, List<string> Skipped, List<Signal> Signals);

    /// <summary>
    /// Reads one side's DLLs that aren't shared libraries into <paramref name="loaded"/>, registering each with that
    /// side's resolver, which then owns it. A file in both folders is listed once. A native DLL is a Native signal; a
    /// file that can't be read is unresolved, never skipped quietly.
    /// </summary>
    private static void LoadAssemblies(IEnumerable<string> dlls, ScanResolver resolver, LoadedFiles loaded)
    {
        foreach (var path in dlls)
        {
            var name = Path.GetFileName(path);
            if (IsLibrary(name))
            {
                if (!loaded.Skipped.Contains(name, StringComparer.OrdinalIgnoreCase)) loaded.Skipped.Add(name);
                continue;
            }
            string hash;
            try
            {
                hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
            }
            catch (Exception e) when (CecilSafe.IsUnreadable(e))
            {
                loaded.Signals.Add(new Signal(SignalKind.UnreadableAssembly, name, "could not be read: " + e.Message));
                continue;
            }
            var firstCopy = loaded.Files.All(f => f.Sha256 != hash);
            var read = CecilSafe.Read(path, resolver);
            if (firstCopy) loaded.Files.Add(new ScannedFile(name, hash, read.Assembly != null));
            if (read.Assembly != null)
            {
                resolver.Add(read.Assembly);
                loaded.Assemblies.Add(read.Assembly);
            }
            else if (read.Native)
                loaded.Signals.Add(new Signal(SignalKind.Native, name, "ships a native (unmanaged) DLL"));
            else
                loaded.Signals.Add(new Signal(SignalKind.UnreadableAssembly, name, "could not be read: " + read.Failure));
        }
    }

    internal static bool IsLibrary(string fileName) =>
        LibraryPrefixes.Any(p => fileName.StartsWith(p, StringComparison.OrdinalIgnoreCase));

    private const string ClientBin = "Win64_Shipping_Client";

    /// <summary>The bin folders a module's code can sit in: the game client and the dedicated server.</summary>
    internal static readonly string[] BinFolders = { ClientBin, "Win64_Shipping_Server" };

    /// <summary>A module's (or the game's) client bin folder.</summary>
    internal static string ClientBinOf(string folder) => BinOf(folder, ClientBin);

    private static string BinOf(string folder, string bin) => Path.Combine(folder, "bin", bin);

    /// <summary>
    /// The game's own bin folder plus every module bin folder under it, for following base types; empty without a
    /// game folder.
    /// </summary>
    internal static List<string> GameBinFolders(string? game)
    {
        if (game is null) return new List<string>();
        var bins = new List<string> { ClientBinOf(game) };
        var modules = Path.Combine(game, "Modules");
        if (Directory.Exists(modules))
            bins.AddRange(Directory.GetDirectories(modules).Select(ClientBinOf));
        return bins;
    }

    /// <summary>
    /// True for the errors raised on files that can't be read (missing or locked files, bad XML or JSON), as opposed to
    /// a bug in the scan, so callers report the file and carry on. Cecil's own failures are caught where Cecil is
    /// called (<see cref="CecilSafe.IsDecodeFailure"/>).
    /// </summary>
    internal static bool IsReadFailure(Exception e) =>
        e is IOException or InvalidDataException or System.Xml.XmlException or UnauthorizedAccessException;

    /// <summary>The highest category any signal points to, and whether anything was left unresolved.</summary>
    public static (Category Category, bool NeedsManualReview) Decide(IEnumerable<Signal> signals)
    {
        var list = signals.ToList();
        var category = list.Select(s => s.Category).OfType<Category>()
            .DefaultIfEmpty(Category.WorksAsIs).Max();
        return (category, list.Any(s => s.Unresolved));
    }
}

/// <summary>
/// Finds assemblies only in the given folders (framework ones from the runtime), so results don't depend on where the
/// tool runs, and hands back and disposes the ones the scan loaded.
/// </summary>
internal sealed class ScanResolver : BaseAssemblyResolver
{
    internal ScanResolver()
    {
        RemoveSearchDirectory(".");
        RemoveSearchDirectory("bin");
        _framework.RemoveSearchDirectory(".");
        _framework.RemoveSearchDirectory("bin");
        Metadata = new BoundedMetadataResolver(this);
    }

    // Cecil's FullName omits the Windows Runtime flag, but that flag changes which files we look for.
    private readonly Dictionary<(string FullName, bool WindowsRuntime), AssemblyDefinition> _resolved = new();
    private readonly Dictionary<(string FullName, bool WindowsRuntime), AssemblyResolutionException> _failed = new();

    private readonly DefaultAssemblyResolver _framework = new();

    private readonly SortedSet<string> _refused = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The file endings Cecil's own folder search tries for an assembly name, in its order.</summary>
    private static readonly string[] Extensions = { ".dll", ".exe" };
    private static readonly string[] WindowsRuntimeExtensions = { ".winmd", ".dll" };

    /// <summary>Assemblies found on the search path but refused because they couldn't be read.</summary>
    internal IReadOnlyCollection<string> Refused => _refused;

    /// <summary>The type lookup every assembly this resolver reads shares, so its bound holds across DLLs.</summary>
    internal BoundedMetadataResolver Metadata { get; }

    /// <inheritdoc />
    public override AssemblyDefinition Resolve(AssemblyNameReference name, ReaderParameters parameters)
    {
        var key = (name.FullName, name.IsWindowsRuntime);
        if (_resolved.TryGetValue(key, out var resolved)) return resolved;
        if (_failed.TryGetValue(key, out var known)) throw known;
        try
        {
            return _resolved[key] = Find(name, parameters);
        }
        catch (AssemblyResolutionException e)
        {
            _failed[key] = e;
            throw;
        }
    }

    /// <summary>
    /// Finds and checks an assembly with the same eager read as the scanned DLLs, so a DLL that can't be read (locked,
    /// damaged, native, or one the scan already refused) is an unresolved reference, not a crash later in the scan. The
    /// search is the scan's own, because Cecil's passes over a file with a damaged header as if it weren't there. Like
    /// Cecil's, it goes on to the next folder after a file it can't read; the name is refused when no copy can be read.
    /// </summary>
    private AssemblyDefinition Find(AssemblyNameReference name, ReaderParameters parameters)
    {
        string? refusedFile = null;
        string? failure = null;
        foreach (var file in FilesNamed(name))
        {
            var read = CecilSafe.Read(file, this);
            if (read.Assembly != null) return read.Assembly;
            refusedFile ??= Path.GetFileName(file);
            failure ??= read.Failure ?? "not a .NET assembly";
        }
        if (IsFramework(name.Name))
        {
            // The framework resolver has no mod search folders, so it cannot reopen a refused local copy.
            parameters.AssemblyResolver = this;
            parameters.MetadataResolver = Metadata;
            try
            {
                return _framework.Resolve(name, parameters);
            }
            catch (AssemblyResolutionException) when (refusedFile != null)
            {
                // Report the unreadable candidate when the runtime cannot supply a replacement.
            }
        }
        if (refusedFile == null) throw new AssemblyResolutionException(name);
        _refused.Add(refusedFile);
        throw new AssemblyResolutionException(name, new BadImageFormatException(failure));
    }

    /// <summary>The files on the search path that could hold the named assembly, in search order.</summary>
    private IEnumerable<string> FilesNamed(AssemblyNameReference name)
    {
        var extensions = name.IsWindowsRuntime ? WindowsRuntimeExtensions : Extensions;
        return GetSearchDirectories().SelectMany(folder => extensions.Select(extension => Path.Combine(folder, name.Name + extension)))
            .Where(File.Exists);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var assembly in _resolved.Values) assembly.Dispose();
            _resolved.Clear();
            _framework.Dispose();
        }
        base.Dispose(disposing);
    }

    private static bool IsFramework(string name) =>
        name is "mscorlib" or "netstandard" ||
        name.StartsWith("System", StringComparison.Ordinal) ||
        name.StartsWith("Microsoft.", StringComparison.Ordinal);

    /// <summary>Makes later lookups of this assembly return this very instance.</summary>
    internal void Add(AssemblyDefinition assembly) =>
        _resolved.TryAdd((assembly.Name.FullName, assembly.Name.IsWindowsRuntime), assembly);
}

/// <summary>
/// Cecil's type lookup with a bound on how deep one lookup can go. Cecil follows a type forwarder (a DLL saying "this
/// type lives in that other DLL") by starting a new lookup inside the current one, so forwarders that point back at
/// each other would recurse until the stack overflows, which ends the whole process and can't be caught. Here such a
/// lookup ends with nothing found and the type is remembered, so the mod gets a review.
/// </summary>
internal sealed class BoundedMetadataResolver : MetadataResolver
{
    /// <summary>
    /// The deepest one lookup may go: each forwarder hop and each level of type nesting adds one. Real DLLs need a
    /// handful (netstandard forwards once or twice).
    /// </summary>
    internal const int MaxDepth = 32;

    private readonly SortedSet<string> _depthLimitedTypes = new(StringComparer.Ordinal);
    private int _depth;
    private bool _hitBound;

    internal BoundedMetadataResolver(IAssemblyResolver assemblyResolver) : base(assemblyResolver)
    {
    }

    /// <summary>Types whose lookup hit the bound, by full name.</summary>
    internal IReadOnlyCollection<string> DepthLimitedTypes => _depthLimitedTypes;

    /// <inheritdoc />
    public override TypeDefinition? Resolve(TypeReference type)
    {
        if (_depth == MaxDepth)
        {
            _hitBound = true;
            return null;
        }
        _depth++;
        try
        {
            return base.Resolve(type);
        }
        finally
        {
            _depth--;
            if (_depth == 0 && _hitBound)
            {
                _hitBound = false;
                _depthLimitedTypes.Add(type.FullName);
            }
        }
    }
}
