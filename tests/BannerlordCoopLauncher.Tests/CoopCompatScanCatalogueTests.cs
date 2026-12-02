using CoopCompatScan;
using Xunit;
using static BannerlordCoopLauncher.Tests.ScanFixtures;

namespace BannerlordCoopLauncher.Tests;

/// <summary>Reading Coop's own patches and types from a Coop module folder.</summary>
public sealed class CoopCompatScanCatalogueTests
{
    [Fact]
    public void The_coop_catalogue_reads_every_coop_dll_for_types_and_patches_but_not_the_libraries_beside_them()
    {
        using var coop = new TempModule("Coop");
        coop.Copy("FixtureMods.dll", coop.ClientBin, asName: "GameInterface.dll");
        coop.Copy("FixtureHelpers.dll", coop.ClientBin, asName: "missions.dll"); // Coop's names match whatever the case
        coop.Copy("GameStubs.dll", coop.ClientBin, asName: "NAudio.Core.dll");

        var catalogue = CoopCatalogue.FromModule(coop.Folder, Array.Empty<string>());

        Assert.True(catalogue.OwnsType("FixtureHelpers.Bank"));
        Assert.False(catalogue.OwnsType("TaleWorlds.CampaignSystem.Hero"));
        Assert.True(catalogue.Patches(CoopGold));
        Assert.Equal(0, catalogue.UnreadableBodies);
    }

    [Fact]
    public void A_coop_dll_cecil_refuses_is_a_clear_error_naming_the_dll()
    {
        using var coop = new TempModule("Coop");
        coop.Copy("FixtureMods.dll", coop.ClientBin, asName: "GameInterface.dll");
        WriteDllCecilRefusesLate(Path.Combine(coop.ClientBin, "Coop.Core.dll"));

        var error = Assert.Throws<InvalidDataException>(() => CoopCatalogue.FromModule(coop.Folder, Array.Empty<string>()));

        Assert.Contains("Coop.Core.dll", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_unreadable_coop_method_body_is_counted_on_its_own_not_as_an_unresolved_patch()
    {
        using var coop = new TempModule("Coop");
        coop.Copy("FixtureMods.dll", coop.ClientBin, asName: "GameInterface.dll");
        var missions = coop.Copy("FixtureHelpers.dll", coop.ClientBin, asName: "Missions.dll");
        var baseline = CoopCatalogue.FromModule(coop.Folder, Array.Empty<string>());
        CorruptMethodHeader(missions, "FixtureHelpers.Bank", "Pay");

        var catalogue = CoopCatalogue.FromModule(coop.Folder, Array.Empty<string>());

        Assert.Equal(baseline.UnreadableBodies + 1, catalogue.UnreadableBodies);
        Assert.Equal(baseline.UnresolvedPatches, catalogue.UnresolvedPatches);
    }
}
