using System.Xml.Linq;

namespace CoopCompatScan;

/// <summary>The parts of a module's SubModule.xml the scan uses.</summary>
/// <param name="Id">The module id, or empty.</param>
/// <param name="Name">The module name, or empty.</param>
/// <param name="Version">The module version, or empty.</param>
/// <param name="DeclaredDlls">Every DLLName in the SubModules list, as a file name.</param>
internal sealed record SubModuleXml(string Id, string Name, string Version, IReadOnlyList<string> DeclaredDlls)
{
    /// <summary>Reads a SubModule.xml. Throws XmlException when the file isn't well formed XML.</summary>
    internal static SubModuleXml Read(string path)
    {
        // XDocument.Load throws on a file without a root element, so Root is always there once it returns.
        var root = XDocument.Load(path).Root!;
        string Value(string element) => root.Element(element)?.Attribute("value")?.Value ?? string.Empty;
        var dlls = root.Element("SubModules")?.Elements("SubModule")
            .Select(s => s.Element("DLLName")?.Attribute("value")?.Value)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Select(n => Path.GetFileName(n!))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList() ?? new List<string>();
        return new SubModuleXml(Value("Id"), Value("Name"), Value("Version"), dlls);
    }
}
