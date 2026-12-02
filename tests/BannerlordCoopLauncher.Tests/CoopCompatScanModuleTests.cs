using CoopCompatScan;
using Mono.Cecil;
using Xunit;
using static BannerlordCoopLauncher.Tests.ScanFixtures;

namespace BannerlordCoopLauncher.Tests;

/// <summary>Scanning a module folder on disk: both bin folders, SubModule.xml, hashes, libraries and damaged files.</summary>
public sealed class CoopCompatScanModuleTests
{
    [Fact]
    public void A_server_build_hook_is_looked_up_in_the_server_dll_not_the_client_copy()
    {
        using var module = new TempModule("Sides");
        module.Copy("FixtureMods.dll", module.ClientBin);
        module.Copy("FixtureServerSide.dll", module.ServerBin);

        var report = module.Scan(gameBins: TestFolder);

        // Only the server build's hook registers; it must be the one counted as a tick entry point.
        Assert.Single(report.Signals, s => s.Kind == SignalKind.RuntimeObject && s.Location == "Fixtures.SideHook.Patcher::Hook");
    }

    [Fact]
    public void A_hook_in_a_shared_dll_is_taken_from_the_patching_codes_own_bin_folder()
    {
        using var module = new TempModule("Split");
        module.Copy("FixtureHooks.dll", module.ClientBin);
        module.Copy("FixtureBootstrap.dll", module.ServerBin);
        WriteServerHooks(Path.Combine(module.ServerBin, "FixtureHooks.dll"));

        var report = module.Scan(gameBins: TestFolder);

        // Only the server copy's hook registers, and Harmony runs that copy on every tick on the server.
        Assert.Single(report.Signals, s => s.Kind == SignalKind.RuntimeObject && s.Location == "Fixtures.SplitHooks.Hooks::Hook");
    }

    /// <summary>The server build of FixtureHooks.dll: Hook gets Register's body, so it registers a definition.</summary>
    private static void WriteServerHooks(string path)
    {
        using var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(AppContext.BaseDirectory);
        using var assembly = AssemblyDefinition.ReadAssembly(Path.Combine(AppContext.BaseDirectory, "FixtureHooks.dll"),
            new ReaderParameters { AssemblyResolver = resolver, InMemory = true });
        var hooks = assembly.MainModule.GetType("Fixtures.SplitHooks.Hooks");
        var hook = hooks.Methods.Single(m => m.Name == "Hook");
        var register = hooks.Methods.Single(m => m.Name == "Register");
        var processor = hook.Body.GetILProcessor();
        hook.Body.Instructions.Clear();
        foreach (var instruction in register.Body.Instructions)
        {
            var copy = instruction.Operand switch
            {
                MethodReference method => processor.Create(instruction.OpCode, method),
                TypeReference type => processor.Create(instruction.OpCode, type),
                FieldReference field => processor.Create(instruction.OpCode, field),
                _ => processor.Create(instruction.OpCode),
            };
            processor.Append(copy);
        }
        assembly.Write(path);
    }

    [Fact]
    public void Without_harmony_or_the_game_on_the_path_the_scan_finishes_and_attributes_it_cant_decode_are_unresolved()
    {
        using var module = new TempModule("Alone");
        module.Copy("FixtureMods.dll", module.ClientBin);

        var report = module.Scan();

        // [HarmonyPatch(typeof(Hero), "Gold", MethodType.Getter)] needs Harmony's MethodType enum to decode.
        Assert.Single(report.Signals, s => s.Kind == SignalKind.DynamicPatch && s.Location == "Fixtures.MemberKinds.GoldGetter::Postfix");
        Assert.True(report.NeedsManualReview);
    }

    [Fact]
    public void A_method_body_cecil_cant_decode_is_unresolved_and_doesnt_stop_the_scan()
    {
        using var module = new TempModule("Broken");
        CorruptMethodHeader(module.Copy("FixtureHelpers.dll", module.ClientBin), "FixtureHelpers.Bank", "Pay");

        var report = module.Scan();

        Assert.Single(report.Signals, s => s.Kind == SignalKind.UnreadableAssembly && s.Location == "FixtureHelpers.Bank::Pay");
        Assert.DoesNotContain(report.Signals, s => s.Kind == SignalKind.DynamicPatch);
        Assert.Equal("Unresolved", report.Verdict);
    }

    [Fact]
    public void A_module_with_no_dlls_works_as_is()
    {
        using var module = new TempModule("ArmorPack");

        var report = module.Scan();

        Assert.Equal("ArmorPack", report.ModuleId);
        Assert.Equal("WorksAsIs", report.Verdict);
        Assert.Single(report.Signals, s => s.Kind == SignalKind.NoCode);
    }

    [Fact]
    public void A_module_scan_hashes_its_dlls_skips_libraries_flags_native_dlls_and_follows_calls_across_its_dlls()
    {
        using var module = new TempModule("Fixtures");
        foreach (var dll in new[] { "FixtureMods.dll", "FixtureHelpers.dll", "0Harmony.dll" }) module.Copy(dll, module.ClientBin);
        // A real native DLL: only a valid PE image without a .NET header counts as native.
        File.Copy(Path.Combine(Environment.SystemDirectory, "version.dll"), Path.Combine(module.ClientBin, "native.dll"));

        var report = module.Scan(new CoopCatalogue(new[] { CoopGold }, coopTypes: Array.Empty<string>(), version: "v0.1.8",
            unresolvedPatches: 0, unreadableBodies: 0), TestFolder);

        Assert.Equal(new[] { "0Harmony.dll" }, report.SkippedFiles);
        Assert.Single(report.Files, f => f.Name == "FixtureMods.dll" && f.Managed && f.Sha256.Length == 64);
        Assert.Single(report.Signals, s => s.Kind == SignalKind.Native && s.Location == "native.dll");
        Assert.Equal("v0.1.8", report.CoopVersion);
        // The click in FixtureMods reaches the write in FixtureHelpers, one DLL away.
        Assert.Single(report.Signals, s => s.Kind == SignalKind.ClientInitiatedWrite &&
                                           s.Path![0] == "Fixtures.CrossDll.BankVM::ExecuteDeposit" &&
                                           s.Path[^1] == "FixtureHelpers.Bank::Pay");
    }

    [Fact]
    public void A_dotnet_dll_with_damaged_metadata_is_unresolved_not_native()
    {
        using var module = new TempModule("Broken");
        BreakMetadataSignature(module.Copy("FixtureHelpers.dll", module.ClientBin, asName: "Broken.dll"));

        AssertUnreadableNotNative(module.Scan(), "Broken.dll");
    }

    [Fact]
    public void A_file_that_is_not_a_pe_image_is_unresolved_not_native()
    {
        using var module = new TempModule("Broken");
        File.WriteAllBytes(Path.Combine(module.ClientBin, "Broken.dll"), new byte[] { 0x4D, 0x5A, 0, 0 });

        AssertUnreadableNotNative(module.Scan(), "Broken.dll");
    }

    [Fact]
    public void A_coff_object_file_is_unresolved_not_native()
    {
        using var module = new TempModule("Broken");
        WriteCoffObject(Path.Combine(module.ClientBin, "Broken.dll"));

        AssertUnreadableNotNative(module.Scan(), "Broken.dll");
    }

    [Fact]
    public void Type_forwarders_that_point_at_each_other_end_the_lookup_and_the_mod_gets_a_review()
    {
        using var module = new TempModule("Forwards");
        WriteForwarderLoopDlls(module.ClientBin);

        var report = module.Scan();

        Assert.Single(report.Signals, s => s.Kind == SignalKind.UnreadableAssembly && s.Location == "F.Looped" &&
                                           s.Detail.Contains("depth limit", StringComparison.Ordinal));
        Assert.Equal("Unresolved", report.Verdict);
    }

    [Fact]
    public void An_attribute_whose_enum_type_sits_behind_looping_forwarders_is_an_unknown_target_not_a_crash()
    {
        using var module = new TempModule("Patches");
        module.Copy("FixtureMods.dll", module.ClientBin);
        using var game = new TempFolder();
        // Harmony's DLL says MethodType lives in another DLL, which sends it straight back.
        WriteForwarderLoop(game.Path, "0Harmony", "HarmonyParts", "HarmonyLib", "MethodType");

        var report = module.Scan(gameBins: new[] { game.Path });

        Assert.Single(report.Signals, s => s.Kind == SignalKind.DynamicPatch && s.Location == "Fixtures.MemberKinds.GoldGetter::Postfix");
        Assert.Single(report.Signals, s => s.Kind == SignalKind.UnreadableAssembly && s.Location == "HarmonyLib.MethodType");
    }

    [Fact]
    public void An_assembly_split_over_several_module_files_is_refused()
    {
        using var assembly = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("Split", new Version(1, 0)), "Split", ModuleKind.Dll);
        assembly.Modules.Add(ModuleDefinition.CreateModule("Second", ModuleKind.NetModule));

        Assert.Throws<BadImageFormatException>(() => CecilSafe.ReadAndCheckMetadata(assembly));
    }

    [Fact]
    public void A_type_lookup_deeper_than_the_bound_finds_nothing_and_one_inside_it_still_resolves()
    {
        using var resolver = new ScanResolver();
        using var assembly = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("Nest", new Version(1, 0)), "Nest",
            new ModuleParameters { Kind = ModuleKind.Dll, AssemblyResolver = resolver, MetadataResolver = resolver.Metadata });
        // Each level of nesting is one lookup inside another: Level0 is the outermost, the last one the innermost.
        var levels = new List<TypeDefinition> { new("N", "Level0", TypeAttributes.Public | TypeAttributes.Class) };
        assembly.MainModule.Types.Add(levels[0]);
        for (var depth = 1; depth <= BoundedMetadataResolver.MaxDepth; depth++)
        {
            levels.Add(new TypeDefinition("", "Level" + depth, TypeAttributes.NestedPublic | TypeAttributes.Class));
            levels[depth - 1].NestedTypes.Add(levels[depth]);
        }

        var atBound = resolver.Metadata.Resolve(ReferenceTo(levels[BoundedMetadataResolver.MaxDepth - 1]));
        var pastBound = resolver.Metadata.Resolve(ReferenceTo(levels[BoundedMetadataResolver.MaxDepth]));

        Assert.Same(levels[BoundedMetadataResolver.MaxDepth - 1], atBound);
        Assert.Null(pastBound);
        Assert.Equal(new[] { levels[BoundedMetadataResolver.MaxDepth].FullName }, resolver.Metadata.DepthLimitedTypes);
    }

    /// <summary>A reference to a (nested) type by name, the way another DLL's code points at it.</summary>
    private static TypeReference ReferenceTo(TypeDefinition type) =>
        new(type.Namespace, type.Name, type.Module, type.Module)
        {
            DeclaringType = type.DeclaringType == null ? null : ReferenceTo(type.DeclaringType),
        };

    [Fact]
    public void A_dependency_with_a_damaged_header_needs_a_review_instead_of_counting_as_not_there()
    {
        using var module = new TempModule("Uses");
        WriteCallerOfDamaged(Path.Combine(module.ClientBin, "Caller.dll"));
        using var game = new TempFolder();
        File.WriteAllBytes(Path.Combine(game.Path, "Damaged.dll"), new byte[] { 0x4D, 0x5A, 0, 0 });

        var report = module.Scan(gameBins: new[] { game.Path });

        Assert.Single(report.Signals, s => s.Kind == SignalKind.UnreadableAssembly && s.Location == "Damaged.dll");
        Assert.Equal("Unresolved", report.Verdict);
    }

    [Fact]
    public void A_damaged_local_framework_copy_does_not_hide_the_runtime_copy()
    {
        using var folder = new TempFolder();
        var name = AssemblyNameReference.Parse(typeof(object).Assembly.FullName!);
        File.WriteAllBytes(Path.Combine(folder.Path, name.Name + ".dll"), new byte[] { 0x4D, 0x5A, 0, 0 });
        using var resolver = new ScanResolver();
        resolver.AddSearchDirectory(folder.Path);

        Assert.Equal(name.Name, resolver.Resolve(name).Name.Name);
        Assert.Empty(resolver.Refused);
    }

    [Fact]
    public void Windows_runtime_lookup_prefers_winmd_over_dll()
    {
        using var folder = new TempFolder();
        var name = new AssemblyNameReference("SampleRuntime", new Version(1, 0)) { IsWindowsRuntime = true };
        using var assembly = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition(name.Name, name.Version), "Runtime", ModuleKind.Dll);
        assembly.Write(Path.Combine(folder.Path, name.Name + ".winmd"));
        File.Copy(typeof(CoopCompatScanModuleTests).Assembly.Location, Path.Combine(folder.Path, name.Name + ".dll"));
        using var resolver = new ScanResolver();
        resolver.AddSearchDirectory(folder.Path);

        Assert.Equal(name.Name, resolver.Resolve(name).Name.Name);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Clr_and_windows_runtime_lookups_cache_results_independently(bool windowsRuntimeFirst, bool hasClrAssembly)
    {
        using var folder = new TempFolder();
        var clr = new AssemblyNameReference("SampleRuntime", new Version(1, 0));
        var winrt = new AssemblyNameReference(clr.Name, clr.Version) { IsWindowsRuntime = true };
        Assert.Equal(clr.FullName, winrt.FullName);
        using var winmd = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition(clr.Name, clr.Version), "WinRT", ModuleKind.Dll);
        winmd.Write(Path.Combine(folder.Path, clr.Name + ".winmd"));
        if (hasClrAssembly)
        {
            using var dll = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition(clr.Name, clr.Version), "CLR", ModuleKind.Dll);
            dll.Write(Path.Combine(folder.Path, clr.Name + ".dll"));
        }
        using var resolver = new ScanResolver();
        resolver.AddSearchDirectory(folder.Path);

        if (windowsRuntimeFirst) Assert.Equal("WinRT", resolver.Resolve(winrt).MainModule.Name);

        if (hasClrAssembly)
            Assert.Equal("CLR", resolver.Resolve(clr).MainModule.Name);
        else
            Assert.Throws<AssemblyResolutionException>(() => resolver.Resolve(clr));

        Assert.Equal("WinRT", resolver.Resolve(winrt).MainModule.Name);
    }

    [Fact]
    public void A_damaged_executable_dependency_is_reported_with_its_filename()
    {
        using var folder = new TempFolder();
        File.WriteAllBytes(Path.Combine(folder.Path, "Damaged.exe"), new byte[] { 0x4D, 0x5A, 0, 0 });
        using var resolver = new ScanResolver();
        resolver.AddSearchDirectory(folder.Path);

        Assert.Throws<AssemblyResolutionException>(() => resolver.Resolve(new AssemblyNameReference("Damaged", new Version(1, 0))));
        Assert.Equal(new[] { "Damaged.exe" }, resolver.Refused);
    }

    [Fact]
    public void A_readable_copy_further_along_the_search_path_is_used_after_a_damaged_one()
    {
        using var module = new TempModule("Uses");
        module.Copy("FixtureMods.dll", module.ClientBin);
        using var damagedFirst = new TempFolder();
        File.WriteAllBytes(Path.Combine(damagedFirst.Path, "GameStubs.dll"), new byte[] { 0x4D, 0x5A, 0, 0 });

        var report = module.Scan(gameBins: new[] { damagedFirst.Path, AppContext.BaseDirectory });

        Assert.DoesNotContain(report.Signals, s => s.Kind == SignalKind.UnreadableAssembly);
        // The good copy was read: only the game method's own body shows this read named call writes.
        Assert.Contains(report.Signals, s => s.Detail == "TaleWorlds.CampaignSystem.Party.MobileParty::GetPosition");
    }

    [Fact]
    public void A_read_named_game_call_whose_game_body_cant_be_decoded_is_unresolved()
    {
        using var module = new TempModule("Reads");
        module.Copy("FixtureMods.dll", module.ClientBin);
        using var game = new TempFolder();
        var stubs = Path.Combine(game.Path, "GameStubs.dll");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "GameStubs.dll"), stubs);
        CorruptMethodHeader(stubs, "TaleWorlds.CampaignSystem.Party.MobileParty", "GetPosition");

        var report = module.Scan(gameBins: new[] { game.Path });

        Assert.Single(report.Signals, s => s.Kind == SignalKind.UnreadableAssembly &&
                                           s.Location == "Fixtures.ReadNamedBodyWrite.PositionVM::Position" &&
                                           s.Detail.EndsWith("TaleWorlds.CampaignSystem.Party.MobileParty::GetPosition", StringComparison.Ordinal));
    }

    private static void AssertUnreadableNotNative(ScanReport report, string dll)
    {
        Assert.Single(report.Signals, s => s.Kind == SignalKind.UnreadableAssembly && s.Location == dll);
        Assert.DoesNotContain(report.Signals, s => s.Kind == SignalKind.Native);
        Assert.Equal("Unresolved", report.Verdict);
    }

    [Fact]
    public void A_base_type_loop_inside_a_dll_makes_it_unreadable()
    {
        using var module = new TempModule("Looped");
        WriteBaseLoopDll(Path.Combine(module.ClientBin, "Looped.dll"));

        var report = module.Scan();

        Assert.Single(report.Signals, s => s.Kind == SignalKind.UnreadableAssembly && s.Location == "Looped.dll" &&
                                           s.Detail.Contains("base type loop", StringComparison.Ordinal));
    }

    [Fact]
    public void A_pinvoke_method_without_a_map_row_does_not_stop_the_scan()
    {
        using var module = new TempModule("NoMap");
        WritePInvokeWithoutMapDll(Path.Combine(module.ClientBin, "NoMap.dll"));

        var report = module.Scan();

        Assert.Single(report.Files, f => f.Name == "NoMap.dll" && f.Managed);
        Assert.DoesNotContain(report.Signals, s => s.Kind == SignalKind.UnreadableAssembly);
    }

    [Fact]
    public void Cecil_failing_during_analysis_gives_the_module_one_unresolved_signal()
    {
        using var folder = new TempFolder();
        var dll = Path.Combine(folder.Path, "Damaged.dll");
        WriteDllCecilRefusesLate(dll);
        // Read without the eager check, so Cecil first fails inside the analysis.
        using var assembly = AssemblyDefinition.ReadAssembly(dll, new ReaderParameters { InMemory = true });

        var signals = ModScanner.Analyze(new[] { assembly }, CoopCatalogue.None, "Damaged");

        var signal = Assert.Single(signals);
        Assert.Equal((SignalKind.UnreadableAssembly, "Damaged"), (signal.Kind, signal.Location));
    }

    [Fact]
    public void A_server_only_module_is_read_from_its_server_folder_and_a_missing_declared_dll_is_unresolved()
    {
        using var module = new TempModule("DedicatedServer.Fixture",
            "<SubModules><SubModule><DLLName value=\"FixtureMods.dll\"/></SubModule>" +
            "<SubModule><DLLName value=\"Gone.dll\"/></SubModule></SubModules>");
        module.Copy("FixtureMods.dll", module.ServerBin);

        var report = module.Scan();

        Assert.Single(report.Files, f => f.Name == "FixtureMods.dll");
        Assert.Single(report.Signals, s => s.Kind == SignalKind.MissingAssembly && s.Location == "Gone.dll");
        Assert.True(report.NeedsManualReview);
    }
}
