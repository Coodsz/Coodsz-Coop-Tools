using CoopCompatScan;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Xunit;
using HeapIndex = System.Reflection.Metadata.Ecma335.HeapIndex;
using MetadataReaderExtensions = System.Reflection.Metadata.Ecma335.MetadataReaderExtensions;
using MetadataTokens = System.Reflection.Metadata.Ecma335.MetadataTokens;
using PEReader = System.Reflection.PortableExecutable.PEReader;
using TableIndex = System.Reflection.Metadata.Ecma335.TableIndex;

namespace BannerlordCoopLauncher.Tests;

/// <summary>Helpers the CoopCompatScan test classes share: temp module folders, a damaged DLL and a ready made report.</summary>
internal static class ScanFixtures
{
    /// <summary>A game method Coop patches, as the fixture mods patch it.</summary>
    internal const string CoopGold = "TaleWorlds.CampaignSystem.Hero::ChangeHeroGold";

    /// <summary>ECMA-335 signature bytes the damaged DLL helpers below write and look for.</summary>
    private const byte ElementTypeClass = 0x12, ElementTypeValueType = 0x11, ElementTypeSzArray = 0x1D, GenericFlag = 0x10;

    /// <summary>A report with the given verdict and no files.</summary>
    internal static ScanReport ReportFor(Category category, bool review, IReadOnlyList<Signal>? signals = null) =>
        new("Mod", "Mod", "v1", category, review, Array.Empty<ScannedFile>(), Array.Empty<string>(),
            signals ?? Array.Empty<Signal>(), CoopVersion: "", CoopPatchedMethods: 0);

    /// <summary>The test output folder, used as the game folder so the fixture DLLs' references resolve.</summary>
    internal static readonly string[] TestFolder = { AppContext.BaseDirectory };

    /// <summary>A new folder under the temp folder, deleted when disposed.</summary>
    internal sealed class TempFolder : IDisposable
    {
        private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("coopscan-");

        internal string Path => _folder.FullName;

        /// <summary>A subfolder, created on first use.</summary>
        internal string Sub(params string[] parts) =>
            Directory.CreateDirectory(System.IO.Path.Combine(new[] { Path }.Concat(parts).ToArray())).FullName;

        public void Dispose() => _folder.Delete(true);
    }

    /// <summary>A module folder with a SubModule.xml in a <see cref="TempFolder"/>.</summary>
    internal sealed class TempModule : IDisposable
    {
        private readonly TempFolder _folder = new();

        /// <param name="id">The module id (also its name).</param>
        /// <param name="subModules">Extra SubModule.xml content, such as a SubModules list.</param>
        internal TempModule(string id, string subModules = "") =>
            File.WriteAllText(System.IO.Path.Combine(Folder, "SubModule.xml"),
                $"<Module><Id value=\"{id}\"/><Name value=\"{id}\"/><Version value=\"v1\"/>{subModules}</Module>");

        internal string Folder => _folder.Path;

        internal string ClientBin => _folder.Sub("bin", "Win64_Shipping_Client");

        internal string ServerBin => _folder.Sub("bin", "Win64_Shipping_Server");

        /// <summary>Copies a DLL from the test folder into a bin folder, under another name if given, and returns its new path.</summary>
        internal string Copy(string dll, string bin, string? asName = null)
        {
            var target = System.IO.Path.Combine(bin, asName ?? dll);
            File.Copy(System.IO.Path.Combine(AppContext.BaseDirectory, dll), target);
            return target;
        }

        internal ScanReport Scan(CoopCatalogue? coop = null, IReadOnlyList<string>? gameBins = null) =>
            ModScanner.ScanModule(Folder, coop ?? CoopCatalogue.None, gameBins ?? Array.Empty<string>());

        public void Dispose() => _folder.Dispose();
    }

    /// <summary>Sets a method's IL header flags to a format Cecil refuses (neither tiny nor fat), leaving the rest valid.</summary>
    internal static void CorruptMethodHeader(string dll, string typeName, string methodName)
    {
        int rva;
        using (var assembly = AssemblyDefinition.ReadAssembly(dll))
            rva = assembly.MainModule.GetType(typeName).Methods.Single(m => m.Name == methodName).RVA;

        int offset;
        using (var stream = File.OpenRead(dll))
        using (var pe = new System.Reflection.PortableExecutable.PEReader(stream))
            Assert.True(pe.PEHeaders.TryGetDirectoryOffset(new System.Reflection.PortableExecutable.DirectoryEntry(rva, 1), out offset));

        var bytes = File.ReadAllBytes(dll);
        bytes[offset] = 0x00;
        File.WriteAllBytes(dll, bytes);
    }

    /// <summary>
    /// Writes a small DLL whose method signature Cecil refuses when it first reads the type's methods: D.Holder.Get
    /// returns "value type: int[]". The DLL itself loads fine.
    /// </summary>
    internal static void WriteDllCecilRefusesLate(string path)
    {
        var name = new AssemblyNameDefinition("Damaged", new Version(1, 0));
        using (var assembly = AssemblyDefinition.CreateAssembly(name, "Damaged", ModuleKind.Dll))
        {
            var module = assembly.MainModule;
            var holder = new TypeDefinition("D", "Holder", TypeAttributes.Public | TypeAttributes.Class, module.TypeSystem.Object);
            module.Types.Add(holder);
            var get = new MethodDefinition("Get", MethodAttributes.Public | MethodAttributes.Static, holder);
            var il = get.Body.GetILProcessor();
            il.Emit(OpCodes.Ldtoken, new ArrayType(module.TypeSystem.Int32)); // gives the DLL an int[] type spec
            il.Emit(OpCodes.Pop);
            il.Emit(OpCodes.Ldnull);
            il.Emit(OpCodes.Ret);
            holder.Methods.Add(get);
            assembly.Write(path);
        }
        MarkArrayAsValueType(path);
    }

    /// <summary>Writes Caller.dll, whose C.Caller.Run calls D.Holder.Get in the DLL <see cref="WriteDllCecilRefusesLate"/> writes.</summary>
    internal static void WriteCallerOfDamaged(string path)
    {
        var name = new AssemblyNameDefinition("Caller", new Version(1, 0));
        using var assembly = AssemblyDefinition.CreateAssembly(name, "Caller", ModuleKind.Dll);
        var module = assembly.MainModule;
        var damaged = new AssemblyNameReference("Damaged", new Version(1, 0));
        module.AssemblyReferences.Add(damaged);
        var holder = new TypeReference("D", "Holder", module, damaged);
        var get = new MethodReference("Get", holder, holder) { HasThis = false };
        var caller = new TypeDefinition("C", "Caller", TypeAttributes.Public | TypeAttributes.Class, module.TypeSystem.Object);
        module.Types.Add(caller);
        var run = new MethodDefinition("Run", MethodAttributes.Public | MethodAttributes.Static, module.TypeSystem.Void);
        var il = run.Body.GetILProcessor();
        il.Emit(OpCodes.Call, get);
        il.Emit(OpCodes.Pop);
        il.Emit(OpCodes.Ret);
        caller.Methods.Add(run);
        assembly.Write(path);
    }

    /// <summary>
    /// Rewrites one method's return type in the DLL's signature blob into "value type: an array type spec", which Cecil
    /// refuses with InvalidOperationException, and only when it first reads that type's methods, not when the DLL loads.
    /// </summary>
    private static void MarkArrayAsValueType(string dll)
    {
        var bytes = File.ReadAllBytes(dll);
        int offset;
        byte token;
        using (var pe = new PEReader(new MemoryStream(bytes)))
        {
            var metadata = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(pe);
            // A type spec for an array whose row fits a one byte TypeDefOrRef token ((row << 2) | 2 below 0x80).
            var arrayRow = Enumerable.Range(1, Math.Min(MetadataReaderExtensions.GetTableRowCount(metadata, TableIndex.TypeSpec), 31))
                .First(row => metadata.GetBlobBytes(metadata.GetTypeSpecification(
                    MetadataTokens.TypeSpecificationHandle(row)).Signature)[0] == ElementTypeSzArray);
            token = (byte)((arrayRow << 2) | 2);
            // A method returning a class through a one byte token: [call conv][param count][CLASS][token].
            var signature = metadata.MethodDefinitions
                .Select(h => metadata.GetMethodDefinition(h).Signature)
                .First(s => IsOneByteClassReturn(metadata.GetBlobBytes(s)));
            // The blob's one byte length prefix comes first, then the call conv and param count.
            offset = pe.PEHeaders.MetadataStartOffset + MetadataReaderExtensions.GetHeapMetadataOffset(metadata, HeapIndex.Blob) +
                     MetadataTokens.GetHeapOffset(signature) + 1 + 2;
        }
        Assert.Equal(ElementTypeClass, bytes[offset]);
        bytes[offset] = ElementTypeValueType;
        bytes[offset + 1] = token;
        File.WriteAllBytes(dll, bytes);
    }

    /// <summary>A short, non generic method signature whose return type is a class named by a one byte token.</summary>
    private static bool IsOneByteClassReturn(byte[] blob)
    {
        var shortBlob = blob.Length is >= 4 and < 0x80;
        return shortBlob && (blob[0] & GenericFlag) == 0 && blob[1] < 0x80 && blob[2] == ElementTypeClass && blob[3] < 0x80;
    }

    /// <summary>Writes Looped.dll, whose types L.A and L.B are each other's base type.</summary>
    internal static void WriteBaseLoopDll(string path)
    {
        var name = new AssemblyNameDefinition("Looped", new Version(1, 0));
        using var assembly = AssemblyDefinition.CreateAssembly(name, "Looped", ModuleKind.Dll);
        var module = assembly.MainModule;
        var a = new TypeDefinition("L", "A", TypeAttributes.Public | TypeAttributes.Class, module.TypeSystem.Object);
        var b = new TypeDefinition("L", "B", TypeAttributes.Public | TypeAttributes.Class, a);
        a.BaseType = b;
        module.Types.Add(a);
        module.Types.Add(b);
        assembly.Write(path);
    }

    /// <summary>
    /// Writes NoMap.dll with a P/Invoke method that has no ImplMap row (the PInvokeImpl flag set, no PInvokeInfo), the
    /// way C++/CLI DLLs ship some methods; Cecil then reports HasPInvokeInfo with a null PInvokeInfo.
    /// </summary>
    internal static void WritePInvokeWithoutMapDll(string path)
    {
        var name = new AssemblyNameDefinition("NoMap", new Version(1, 0));
        using var assembly = AssemblyDefinition.CreateAssembly(name, "NoMap", ModuleKind.Dll);
        var module = assembly.MainModule;
        var type = new TypeDefinition("N", "Native", TypeAttributes.Public | TypeAttributes.Class, module.TypeSystem.Object);
        var method = new MethodDefinition("Call", MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.PInvokeImpl,
            module.TypeSystem.Void);
        type.Methods.Add(method);
        module.Types.Add(type);
        assembly.Write(path);
    }

    /// <summary>
    /// Writes ForwardA.dll and ForwardB.dll, which each say the type F.Looped lives in the other, and User.dll, whose
    /// U.Child has F.Looped (looked up in ForwardA) as its base type.
    /// </summary>
    internal static void WriteForwarderLoopDlls(string folder)
    {
        WriteForwarderLoop(folder, "ForwardA", "ForwardB", "F", "Looped");

        using var assembly = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("User", new Version(1, 0)), "User", ModuleKind.Dll);
        var module = assembly.MainModule;
        var forwardA = new AssemblyNameReference("ForwardA", new Version(1, 0));
        module.AssemblyReferences.Add(forwardA);
        var looped = new TypeReference("F", "Looped", module, forwardA);
        module.Types.Add(new TypeDefinition("U", "Child", TypeAttributes.Public | TypeAttributes.Class, looped));
        assembly.Write(Path.Combine(folder, "User.dll"));
    }

    /// <summary>Writes two DLLs with no types of their own that each say the given type lives in the other.</summary>
    internal static void WriteForwarderLoop(string folder, string first, string second, string typeNamespace, string typeName)
    {
        WriteForwarder(folder, first, second, typeNamespace, typeName);
        WriteForwarder(folder, second, first, typeNamespace, typeName);
    }

    private static void WriteForwarder(string folder, string name, string forwardsTo, string typeNamespace, string typeName)
    {
        using var assembly = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition(name, new Version(1, 0)), name, ModuleKind.Dll);
        var module = assembly.MainModule;
        var target = new AssemblyNameReference(forwardsTo, new Version(1, 0));
        module.AssemblyReferences.Add(target);
        module.ExportedTypes.Add(new ExportedType(typeNamespace, typeName, module, target) { Attributes = TypeAttributes.Forwarder });
        assembly.Write(Path.Combine(folder, name + ".dll"));
    }

    /// <summary>
    /// Writes a COFF object file (what a compiler hands the linker): just the 20 byte COFF header for x64 with no
    /// sections. Its headers read cleanly, but it has no PE header, so Windows can't load it as a DLL.
    /// </summary>
    internal static void WriteCoffObject(string path)
    {
        var header = new byte[20];
        header[0] = 0x64; // Machine: 0x8664 (x64), low byte first
        header[1] = 0x86;
        File.WriteAllBytes(path, header);
    }

    /// <summary>Zeroes the "BSJB" signature of the DLL's .NET metadata, so the CLR header is there but its metadata isn't valid.</summary>
    internal static void BreakMetadataSignature(string dll)
    {
        var bytes = File.ReadAllBytes(dll);
        int offset;
        using (var pe = new PEReader(new MemoryStream(bytes)))
            offset = pe.PEHeaders.MetadataStartOffset;
        Assert.Equal((byte)'B', bytes[offset]);
        Array.Clear(bytes, offset, 4);
        File.WriteAllBytes(dll, bytes);
    }
}
