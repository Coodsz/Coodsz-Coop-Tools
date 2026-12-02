using CoopCompatScan;
using Xunit;
using static BannerlordCoopLauncher.Tests.ScanFixtures;

namespace BannerlordCoopLauncher.Tests;

/// <summary>
/// The command line: parsing options and the exit codes. Every test that runs Program.Main lives in this class, so the
/// tests that capture the error output never run at the same time as each other.
/// </summary>
public sealed class CoopCompatScanCommandLineTests
{
    /// <summary>Runs the tool and returns its exit code and what it wrote to the error output.</summary>
    private static (int Code, string Errors) Run(params string[] args)
    {
        var errors = new StringWriter();
        var original = Console.Error;
        Console.SetError(errors);
        try
        {
            return (CoopCompatScan.Program.Main(args), errors.ToString());
        }
        finally
        {
            Console.SetError(original);
        }
    }

    [Fact]
    public void Any_option_ends_a_mods_list()
    {
        var parsed = CoopCompatScan.Program.Arguments.Parse(new[] { "calibrate", "k.json", "--mods", "a", "--out", "o", "b" });

        Assert.Equal(new[] { "a" }, parsed.Mods);
        Assert.Equal(new[] { "k.json", "b" }, parsed.Positional);
        Assert.Equal("o", parsed.Out);
    }

    [Fact]
    public void A_scan_reports_a_folder_it_cant_read_scans_the_rest_and_exits_with_2()
    {
        using var module = new TempModule("Readable");
        using var other = new TempFolder();
        var broken = other.Sub("Broken");
        File.WriteAllText(Path.Combine(broken, "SubModule.xml"), "<Module><Id value=");
        using var output = new TempFolder();

        var (code, errors) = Run("scan", broken, module.Folder, "--out", output.Path);

        Assert.Equal(2, code);
        Assert.Contains(broken + ":", errors, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(output.Path, "Readable.json")));
    }

    [Fact]
    public void A_dll_with_a_signature_cecil_refuses_is_unresolved_even_when_a_sibling_calls_it_and_the_next_mod_is_scanned()
    {
        using var damaged = new TempModule("Damaged");
        WriteDllCecilRefusesLate(Path.Combine(damaged.ClientBin, "Damaged.dll"));
        WriteCallerOfDamaged(Path.Combine(damaged.ClientBin, "Caller.dll"));
        using var fine = new TempModule("Fine");
        using var output = new TempFolder();

        var (code, _) = Run("scan", damaged.Folder, fine.Folder, "--out", output.Path);

        Assert.Equal(0, code);
        using var report = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(output.Path, "Damaged.json")));
        var unreadable = report.RootElement.GetProperty("Signals").EnumerateArray()
            .Where(s => s.GetProperty("Kind").GetString() == "UnreadableAssembly")
            .Select(s => s.GetProperty("Location").GetString());
        Assert.Equal(new[] { "Damaged.dll" }, unreadable);
        Assert.True(File.Exists(Path.Combine(output.Path, "Fine.json")));
    }

    [Fact]
    public void Calibration_that_finds_no_known_mod_exits_with_a_failure_and_says_why()
    {
        using var empty = new TempFolder();
        var path = Path.Combine(AppContext.BaseDirectory, "known-mods.json");

        var (code, errors) = Run("calibrate", path, "--mods", empty.Path);

        Assert.Equal(1, code);
        Assert.Contains("No known mod got a checked verdict", errors, StringComparison.Ordinal);
    }

    [Fact]
    public void The_command_line_with_no_arguments_prints_usage_and_fails()
    {
        Assert.Equal(2, Run().Code);
    }

    [Theory]
    [InlineData("scan", "x", "--bogus")]
    [InlineData("scan", "x", "--coop")]
    [InlineData("scan", "x", "--game", "--bogus")]
    public void The_command_line_rejects_unknown_options_and_missing_or_option_shaped_values(params string[] args)
    {
        Assert.Throws<ArgumentException>(() => CoopCompatScan.Program.Arguments.Parse(args));
    }
}
