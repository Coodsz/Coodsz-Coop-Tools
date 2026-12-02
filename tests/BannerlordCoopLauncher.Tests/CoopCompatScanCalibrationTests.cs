using CoopCompatScan;
using Xunit;
using static BannerlordCoopLauncher.Tests.ScanFixtures;

namespace BannerlordCoopLauncher.Tests;

/// <summary>Calibration against the known mod list: loading, grading, finding modules and the exit code.</summary>
public sealed class CoopCompatScanCalibrationTests
{
    private const string Unread = "B is known to need work but couldn't be read, so its bound went unchecked.";
    private const string NothingGraded = "No known mod got a checked verdict from the --mods folders.";

    [Theory]
    [InlineData("{ \"mods\": [ { \"id\": \"Both\", \"atLeast\": \"ThinAdapter\", \"atMost\": \"RealWork\", \"source\": \"test\" } ] }")]
    [InlineData("{ \"mods\": [ { \"id\": \"Neither\", \"source\": \"test\" } ] }")]
    [InlineData("{ \"mods\": [ { \"id\": \"NoSource\", \"atLeast\": \"ThinAdapter\" } ] }")]
    [InlineData("{ \"mods\": [ { \"atLeast\": \"ThinAdapter\", \"source\": \"test\" } ] }")] // no id
    [InlineData("{ \"mods\": [ null ] }")]
    [InlineData("{ \"mods\": [ { \"id\": \"A\", \"atLeast\": \"ThinAdapter\", \"source\": \"test\" }, ] }")] // trailing comma
    public void Loading_a_known_mod_list_refuses_bad_json_and_entries_without_an_id_one_bound_or_a_source(string json)
    {
        using var folder = new TempFolder();
        var path = Path.Combine(folder.Path, "known-mods.json");
        File.WriteAllText(path, json);

        var error = Assert.Throws<InvalidDataException>(() => Calibration.Load(path));
        Assert.Contains(path, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Category.ThinAdapter, null, Category.WorksAsIs, false, CalibrationOutcome.Fail)]
    [InlineData(Category.ThinAdapter, null, Category.RealWork, false, CalibrationOutcome.Pass)]
    [InlineData(null, Category.SettingsSyncOnly, Category.ThinAdapter, false, CalibrationOutcome.Over)]
    [InlineData(null, Category.SettingsSyncOnly, Category.WorksAsIs, false, CalibrationOutcome.Pass)]
    [InlineData(null, Category.SettingsSyncOnly, Category.WorksAsIs, true, CalibrationOutcome.Review)]
    [InlineData(null, Category.ThinAdapter, Category.ThinAdapter, true, CalibrationOutcome.Review)]
    public void Calibration_fails_only_when_a_mod_known_to_need_work_comes_out_safer(
        Category? atLeast, Category? atMost, Category scanned, bool review, CalibrationOutcome expected)
    {
        var row = Calibration.Grade(new KnownMod("Mod", atLeast, atMost, "test"), ReportFor(scanned, review));

        Assert.Equal(expected, row.Outcome);
    }

    [Fact]
    public void Finding_modules_takes_the_first_root_warns_about_a_second_copy_and_skips_broken_xml()
    {
        using var first = new TempFolder();
        using var second = new TempFolder();
        static void Module(TempFolder root, string folder, string xml) =>
            File.WriteAllText(Path.Combine(root.Sub(folder), "SubModule.xml"), xml);
        Module(first, "A", "<Module><Id value=\"Same\"/></Module>");
        Module(second, "B", "<Module><Id value=\"Same\"/></Module>");
        Module(second, "Broken", "<Module><Id value=");
        var warnings = new List<string>();

        var found = Calibration.FindModules(new[] { first.Path, second.Path }, warnings.Add);

        Assert.Equal(Path.Combine(first.Path, "A"), found["Same"]);
        Assert.Single(found);
        Assert.Single(warnings, w => w.StartsWith("Same is in two places", StringComparison.Ordinal));
        Assert.Single(warnings, w => w.Contains("unreadable", StringComparison.Ordinal));
    }

    [Fact]
    public void Calibration_marks_a_known_mod_that_is_not_installed_as_missing()
    {
        using var empty = new TempFolder();

        var rows = Calibration.Run(new[] { new KnownMod("NotHere", Category.ThinAdapter, null, "test") },
            new[] { empty.Path }, CoopCatalogue.None, Array.Empty<string>(), _ => { });

        Assert.Equal(CalibrationOutcome.Missing, Assert.Single(rows).Outcome);
    }

    [Fact]
    public void A_known_mod_whose_scan_throws_a_read_error_is_an_error_row_the_run_goes_on_and_calibration_fails()
    {
        using var root = new TempFolder();
        foreach (var id in new[] { "Damaged", "Fine" })
            File.WriteAllText(Path.Combine(root.Sub(id), "SubModule.xml"), $"<Module><Id value=\"{id}\"/></Module>");
        var mods = new[]
        {
            new KnownMod("Damaged", Category.ThinAdapter, null, "test"),
            new KnownMod("Fine", null, Category.WorksAsIs, "test"),
        };

        var rows = Calibration.Run(mods, new[] { root.Path },
            folder => folder.EndsWith("Damaged", StringComparison.Ordinal)
                ? throw new IOException("locked file")
                : ReportFor(Category.WorksAsIs, false),
            _ => { });

        Assert.Equal(new[] { CalibrationOutcome.Error, CalibrationOutcome.Pass }, rows.Select(r => r.Outcome));
        Assert.Equal("locked file", rows[0].Note);
        Assert.Equal("Damaged is known to need work but couldn't be read, so its bound went unchecked.",
            Calibration.FailureReason(rows));
    }

    /// <summary>Two known mods, A and B, each with its own bound and outcome; the note of each row is its outcome.</summary>
    [Theory]
    [InlineData(Category.ThinAdapter, null, CalibrationOutcome.Pass, Category.ThinAdapter, null, CalibrationOutcome.Pass, null)]
    [InlineData(Category.ThinAdapter, null, CalibrationOutcome.Pass, Category.ThinAdapter, null, CalibrationOutcome.Fail,
        "B is known to need work but came out safer: Fail")]
    [InlineData(Category.ThinAdapter, null, CalibrationOutcome.Pass, Category.ThinAdapter, null, CalibrationOutcome.Error, Unread)]
    [InlineData(Category.ThinAdapter, null, CalibrationOutcome.Missing, Category.ThinAdapter, null, CalibrationOutcome.Missing,
        NothingGraded)]
    [InlineData(null, Category.WorksAsIs, CalibrationOutcome.Review, null, Category.WorksAsIs, CalibrationOutcome.Review,
        NothingGraded)] // Review proves nothing
    [InlineData(null, Category.WorksAsIs, CalibrationOutcome.Over, null, Category.WorksAsIs, CalibrationOutcome.Missing, null)]
    [InlineData(null, Category.WorksAsIs, CalibrationOutcome.Error, Category.ThinAdapter, null, CalibrationOutcome.Pass,
        null)] // an unreadable known working mod alone doesn't fail
    public void Calibration_fails_on_a_wrong_verdict_an_unchecked_required_bound_or_nothing_graded(
        Category? atLeastA, Category? atMostA, CalibrationOutcome outcomeA,
        Category? atLeastB, Category? atMostB, CalibrationOutcome outcomeB, string? expectedReason)
    {
        var rows = new[]
        {
            new CalibrationRow(new KnownMod("A", atLeastA, atMostA, "test"), null, outcomeA, outcomeA.ToString()),
            new CalibrationRow(new KnownMod("B", atLeastB, atMostB, "test"), null, outcomeB, outcomeB.ToString()),
        };

        Assert.Equal(expectedReason, Calibration.FailureReason(rows));
    }

    [Fact]
    public void The_shipped_known_mod_list_loads_with_ten_mods_known_to_need_work_and_nine_known_to_work()
    {
        var mods = Calibration.Load(Path.Combine(AppContext.BaseDirectory, "known-mods.json"));

        Assert.Equal(10, mods.Count(m => m.AtLeast.HasValue));
        Assert.Equal(9, mods.Count(m => m.AtMost.HasValue));
    }
}
