using System.IO;
using BannerlordCoopLauncher.Core.Modules;
using BannerlordCoopLauncher.Core.Parsing;
using PublicCoopInstall = BannerlordCoopLauncher.Core.Modules.CoopInstall;

namespace CoopCompatScanner;

/// <summary>Adapts the scanner's Coop lookup to the public tools' older Core API.</summary>
internal static class CoopInstall
{
    internal const string WorkshopId = PublicCoopInstall.WorkshopId;

    internal static CoopCopy? InModules(string? gameRoot, bool nightly)
    {
        if (!nightly) return PublicCoopInstall.InModules(gameRoot);
        if (string.IsNullOrWhiteSpace(gameRoot)) return null;
        var modules = Path.Combine(gameRoot, "Modules");
        try
        {
            return Directory.GetDirectories(modules)
                .OrderBy(folder => Path.GetFileName(folder).Equals(BannerlordCoopModules.Coop, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(folder => Path.GetFileName(folder), StringComparer.OrdinalIgnoreCase)
                .Select(folder => Read(folder, inModules: true, nightly: true))
                .FirstOrDefault(copy => copy != null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static CoopCopy? Read(string directory, bool inModules, bool nightly)
    {
        if (!nightly) return PublicCoopInstall.Read(directory, inModules);
        try
        {
            var xml = File.ReadAllText(Path.Combine(directory, "SubModule.xml"));
            return SubModuleXml.TryRead(xml, out var info, out _) && info != null && BannerlordCoopModules.IsEither(info.Id)
                ? new CoopCopy(directory, info.Version ?? string.Empty, inModules)
                : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
