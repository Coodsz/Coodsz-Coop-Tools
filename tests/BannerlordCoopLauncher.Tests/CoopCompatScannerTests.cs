using System.Text.Json;
using BannerlordCoopLauncher.Core.IO;
using BannerlordCoopLauncher.Core.Steam;
using CoopCompatScan;
using CoopCompatScanner;
using Xunit;
using static BannerlordCoopLauncher.Tests.ScanFixtures;

namespace BannerlordCoopLauncher.Tests;

/// <summary>
/// The Coop Compat Scanner window's logic (tools\CoopCompatScanner), which has no WPF in it: the verdict labels, the
/// folder lookup, the mod list, the scan run and the export.
/// </summary>
public sealed class CoopCompatScannerTests
{
    private static ModEntry Mod(string name, string folder = "") => new(name, name, "v1", folder.Length > 0 ? folder : @"C:\mods\" + name, ModSource.Modules);

    private static ScanReport Report(Category category, bool review, params Signal[] signals) =>
        new("Id", string.Empty, string.Empty, category, review, Array.Empty<ScannedFile>(), Array.Empty<string>(), signals, "v0.1.8", 1);

    private static Signal Sig(SignalKind kind) => new(kind, "Type::Method", "detail");

    /// <summary>Hands back a scripted report per mod name and records what it was asked.</summary>
    private sealed class FakeEngine : IScanEngine
    {
        internal Func<ModEntry, ModOutcome> OnScan = mod => new ModOutcome(mod, Report(Category.WorksAsIs, false), null);
        internal Func<ScanContext> OnPrepare = () => new ScanContext(CoopCatalogue.None, Array.Empty<string>(), null);
        internal List<string> Scanned { get; } = new();

        public ScanContext Prepare(string? coopFolder, string? gameFolder) => OnPrepare();

        public ModOutcome Scan(ModEntry mod, ScanContext context)
        {
            Scanned.Add(mod.Name);
            return OnScan(mod);
        }
    }

    /// <summary>Answers folder dialogs from a queue, keeps the copied text and runs posted actions at once.</summary>
    private sealed class FakeShell : IScannerShell
    {
        internal Queue<string?> Picks { get; } = new();
        internal string? Copied { get; private set; }
        internal bool ClipboardBusy { get; set; }
        internal Action<Action> Dispatch { get; set; } = action => action();

        public string? PickFolder(string title, string? startFolder) => Picks.Count > 0 ? Picks.Dequeue() : null;

        public bool CopyText(string text)
        {
            if (ClipboardBusy) return false;
            Copied = text;
            return true;
        }

        public void Post(Action action) => Dispatch(action);
    }

    /// <summary>A Bannerlord folder (the exe and a Modules folder) with one module folder per given id.</summary>
    private static string WriteGame(string root, params string[] moduleIds)
    {
        var game = Path.Combine(root, "Mount & Blade II Bannerlord");
        var bin = Directory.CreateDirectory(Path.Combine(game, "bin", "Win64_Shipping_Client")).FullName;
        File.WriteAllText(Path.Combine(bin, "Bannerlord.exe"), string.Empty);
        Directory.CreateDirectory(Path.Combine(game, "Modules"));
        foreach (var id in moduleIds) WriteMod(Path.Combine(game, "Modules", id), id);
        return game;
    }

    private static void WriteMod(string folder, string id, string? name = null)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "SubModule.xml"),
            $"<Module><Name value=\"{name ?? id}\"/><Id value=\"{id}\"/><Version value=\"v1.2.3\"/></Module>");
    }

    private static ScannerViewModel Model(FakeEngine engine, FakeShell shell, ScannerFolders folders, ScannerSettings? settings = null) =>
        new(engine, shell, settings ?? new ScannerSettings(), null, _ => folders, () => new DateTime(2026, 12, 2, 14, 5, 0));

    // ---- Verdicts ----

    [Theory]
    [InlineData(Category.WorksAsIs, ScanVerdict.WorksAsIs, "Works as is")]
    [InlineData(Category.SettingsSyncOnly, ScanVerdict.SettingsSyncOnly, "Settings sync only")]
    [InlineData(Category.ThinAdapter, ScanVerdict.ThinAdapter, "Thin adapter")]
    [InlineData(Category.RealWork, ScanVerdict.RealWork, "Real work")]
    [InlineData(Category.Blocked, ScanVerdict.Blocked, "Blocked")]
    public void Each_scanner_category_keeps_its_own_label(Category category, ScanVerdict verdict, string label)
    {
        var row = new ResultRow(new ModOutcome(Mod("A"), Report(category, false), null));

        Assert.Equal(verdict, row.Verdict);
        Assert.Equal(label, row.VerdictText);
        Assert.False(row.NeedsReview);
        Assert.Equal(label, row.VerdictLine);
    }

    [Theory]
    [InlineData(Category.WorksAsIs)]
    [InlineData(Category.SettingsSyncOnly)]
    public void A_safe_category_with_code_the_scan_could_not_follow_is_unresolved(Category category)
    {
        var report = Report(category, true, Sig(SignalKind.McmSettings), Sig(SignalKind.UnfollowableCode));
        var row = new ResultRow(new ModOutcome(Mod("A"), report, null));

        Assert.Equal("Unresolved", report.Verdict);
        Assert.Equal(ScanVerdict.Unresolved, row.Verdict);
        Assert.Equal("Unresolved (manual review)", row.VerdictText);
        // The name already says manual review, so there is no second flag.
        Assert.False(row.NeedsReview);
        Assert.Equal(SignalText.Title(SignalKind.UnfollowableCode), row.MainReason);
    }

    [Theory]
    [InlineData(Category.ThinAdapter, "Thin adapter, manual review")]
    [InlineData(Category.RealWork, "Real work, manual review")]
    [InlineData(Category.Blocked, "Blocked, manual review")]
    public void A_higher_category_stays_and_shows_the_manual_review_flag_next_to_it(Category category, string line)
    {
        var inCategory = category switch
        {
            Category.ThinAdapter => SignalKind.StateCall,
            Category.RealWork => SignalKind.RuntimeObject,
            _ => SignalKind.SaveSystemPatch,
        };
        var row = new ResultRow(new ModOutcome(Mod("A"), Report(category, true, Sig(SignalKind.DynamicPatch), Sig(inCategory)), null));

        Assert.Equal(VerdictRules.Label(category), row.VerdictText);
        Assert.True(row.NeedsReview);
        Assert.Equal("manual review", row.ReviewTag);
        Assert.Equal(line, row.VerdictLine);
        Assert.NotEqual(string.Empty, row.ReviewMeaning);
        // The reason is the finding in the category, not the part that could not be followed.
        Assert.Equal(SignalText.Title(inCategory), row.MainReason);
    }

    [Fact]
    public void The_meanings_are_the_one_liners_of_the_scanners_readme()
    {
        Assert.Equal("Install on the server and every player.", VerdictRules.Meaning(ScanVerdict.WorksAsIs));
        Assert.Equal("Works when every PC uses the host's MCM settings.", VerdictRules.Meaning(ScanVerdict.SettingsSyncOnly));
        Assert.Equal("The logic is fine but runs in the wrong place.", VerdictRules.Meaning(ScanVerdict.ThinAdapter));
        Assert.Equal("Needs new sync.", VerdictRules.Meaning(ScanVerdict.RealWork));
        Assert.Equal("Clashes with how Coop works.", VerdictRules.Meaning(ScanVerdict.Blocked));
        Assert.StartsWith("The scan could not follow some code", VerdictRules.Meaning(ScanVerdict.Unresolved), StringComparison.Ordinal);
    }

    [Fact]
    public void A_mod_with_no_finding_says_so_and_a_data_only_mod_says_it_has_no_code()
    {
        Assert.Equal(VerdictRules.NothingFound, VerdictRules.MainReason(Report(Category.WorksAsIs, false, Sig(SignalKind.UiType))));
        Assert.Equal(SignalText.Title(SignalKind.NoCode), VerdictRules.MainReason(Report(Category.WorksAsIs, false, Sig(SignalKind.NoCode))));
    }

    [Fact]
    public void An_unresolved_mod_names_an_unreadable_dll_before_other_code_it_could_not_follow()
    {
        var report = Report(Category.WorksAsIs, true, Sig(SignalKind.UnfollowableCode), Sig(SignalKind.UnreadableAssembly));

        Assert.Equal(SignalKind.UnreadableAssembly, VerdictRules.MainSignal(report)!.Kind);
    }

    [Fact]
    public void Every_signal_kind_has_plain_words_and_a_weight()
    {
        foreach (var kind in Enum.GetValues<SignalKind>())
        {
            var title = SignalText.Title(kind);
            Assert.NotEqual(kind.ToString(), title);
            Assert.Contains(' ', title);
            var weight = SignalText.Weight(Sig(kind));
            var expected = Sig(kind).Unresolved ? "Manual review"
                : Signal.CategoryOf(kind) is { } category ? VerdictRules.Label(category)
                : "Note";
            Assert.Equal(expected, weight);
        }
    }

    [Fact]
    public void A_mod_that_could_not_be_read_has_no_verdict_and_shows_the_error()
    {
        var row = new ResultRow(new ModOutcome(Mod("Broken"), null, "No SubModule.xml in the folder"));

        Assert.Equal(ScanVerdict.CouldNotRead, row.Verdict);
        Assert.Equal("Couldn't read", row.VerdictText);
        Assert.Equal("No SubModule.xml in the folder", row.MainReason);
        Assert.True(row.HasNoSignals);
        Assert.False(row.NeedsReview);
    }

    [Fact]
    public void A_row_takes_the_name_and_version_the_scanner_read_and_the_lists_own_when_it_read_none()
    {
        var read = new ScanReport("Id", "Real Name", "v9", Category.WorksAsIs, false, Array.Empty<ScannedFile>(), Array.Empty<string>(),
            Array.Empty<Signal>(), string.Empty, 0);

        var named = new ResultRow(new ModOutcome(Mod("Folder Name"), read, null));
        var unnamed = new ResultRow(new ModOutcome(Mod("Folder Name"), Report(Category.WorksAsIs, false), null));

        Assert.Equal(("Real Name", "v9"), (named.Name, named.Version));
        Assert.Equal(("Folder Name", "v1"), (unnamed.Name, unnamed.Version));
    }

    [Fact]
    public void A_rows_signals_list_patch_work_then_manual_review_then_settings_then_notes()
    {
        var report = Report(Category.RealWork, true, Sig(SignalKind.UiType), Sig(SignalKind.UnfollowableCode), Sig(SignalKind.McmSettings),
            Sig(SignalKind.RuntimeObject), new Signal(SignalKind.ClientInitiatedWrite, "Vm::Click", "Hero::Heal", new[] { "Vm::Click", "Shop::Buy" }));
        var row = new ResultRow(new ModOutcome(Mod("A"), report, null));

        Assert.Equal(new[] { "RuntimeObject", "ClientInitiatedWrite", "UnfollowableCode", "McmSettings", "UiType" }, row.Signals.Select(s => s.Kind));
        Assert.Equal("Vm::Click > Shop::Buy", row.Signals[1].Path);
        Assert.Null(row.Signals[0].Path);
    }

    // ---- Folders ----

    [Fact]
    public void The_game_the_workshop_folder_of_its_library_and_coop_in_modules_are_found_from_steam()
    {
        using var steam = new TempFolder();
        var game = WriteGame(steam.Sub("steamapps", "common"), "ModA");
        File.WriteAllText(Path.Combine(steam.Sub("steamapps"), "appmanifest_261550.acf"),
            "\"AppState\"\n{\n\t\"installdir\"\t\t\"Mount & Blade II Bannerlord\"\n}\n");
        var workshop = steam.Sub("steamapps", "workshop", "content", "261550");
        WriteMod(Path.Combine(workshop, "3770450698"), "Coop");
        WriteMod(Path.Combine(game, "Modules", "Coop"), "Coop");

        var folders = ScannerPathFinder.Resolve(new ScannerSettings(), steam.Path.ToUpperInvariant());

        // Found folders come back spelled as they are on disk.
        Assert.Equal(PathCasing.OnDisk(game), folders.Game);
        Assert.Equal(PathCasing.OnDisk(workshop), folders.Workshop);
        // The game loads the Modules copy first, so that is the Coop a mod is checked against.
        Assert.Equal(PathCasing.OnDisk(Path.Combine(game, "Modules", "Coop")), folders.Coop);
    }

    [Fact]
    public void Coop_comes_from_the_workshop_item_when_the_modules_folder_has_none()
    {
        using var steam = new TempFolder();
        WriteGame(steam.Sub("steamapps", "common"));
        File.WriteAllText(Path.Combine(steam.Sub("steamapps"), "appmanifest_261550.acf"),
            "\"AppState\"\n{\n\t\"installdir\"\t\t\"Mount & Blade II Bannerlord\"\n}\n");
        var item = Path.Combine(steam.Sub("steamapps", "workshop", "content", "261550"), "3770450698");
        WriteMod(item, "Coop");

        var folders = ScannerPathFinder.Resolve(new ScannerSettings(), steam.Path);

        Assert.Equal(PathCasing.OnDisk(item), folders.Coop);
    }

    [Fact]
    public void Without_steam_nothing_is_found_and_a_saved_pick_that_is_still_there_wins()
    {
        using var picked = new TempFolder();

        var none = ScannerPathFinder.Resolve(new ScannerSettings(), null);
        var kept = ScannerPathFinder.Resolve(new ScannerSettings { GameFolder = picked.Path, CoopFolder = Path.Combine(picked.Path, "gone") }, null);

        Assert.Equal(new ScannerFolders(null, null, null), none);
        Assert.Equal(picked.Path, kept.Game);
        // A saved folder that was deleted is looked up again, and without Steam that finds nothing.
        Assert.Null(kept.Coop);
    }

    [Fact]
    public void A_picked_steam_folder_gives_its_261550_folder_and_a_folder_without_mods_is_refused()
    {
        using var steam = new TempFolder();
        var workshop = steam.Sub("steamapps", "workshop", "content", "261550");
        WriteMod(Path.Combine(workshop, "123"), "ModA");
        using var empty = new TempFolder();

        Assert.Equal(workshop, ScannerPathFinder.CheckWorkshop(steam.Path));
        Assert.Equal(workshop, ScannerPathFinder.CheckWorkshop(workshop));
        Assert.Null(ScannerPathFinder.CheckWorkshop(empty.Path));
        Assert.Null(ScannerPathFinder.CheckWorkshop(" "));
    }

    [Fact]
    public void A_picked_coop_folder_must_hold_coop_and_a_nightly_counts()
    {
        using var root = new TempFolder();
        WriteMod(root.Sub("Coop"), "Coop");
        WriteMod(root.Sub("Nightly"), "CoopNightly");
        WriteMod(root.Sub("Other"), "Diplomacy");

        Assert.NotNull(ScannerPathFinder.CheckCoop(root.Sub("Coop")));
        Assert.NotNull(ScannerPathFinder.CheckCoop(root.Sub("Nightly")));
        Assert.Null(ScannerPathFinder.CheckCoop(root.Sub("Other")));
        Assert.Null(ScannerPathFinder.CheckCoop(root.Sub("Empty")));
    }

    [Fact]
    public void A_picked_folder_inside_the_game_gives_the_game_folder()
    {
        using var root = new TempFolder();
        var game = WriteGame(root.Path);

        Assert.Equal(game, ScannerPathFinder.CheckGame(Path.Combine(game, "Modules")));
        Assert.Null(ScannerPathFinder.CheckGame(root.Sub("Elsewhere")));
    }

    [Fact]
    public void Settings_survive_a_save_and_a_damaged_file_gives_fresh_ones()
    {
        using var folder = new TempFolder();
        var path = Path.Combine(folder.Path, "sub", "settings.json");

        Assert.True(new ScannerSettings { GameFolder = @"D:\Game", WorkshopFolder = @"D:\W", CoopFolder = @"D:\Coop", SaveFolder = @"D:\Out" }.Save(path));
        var loaded = ScannerSettings.Load(path);
        File.WriteAllText(path, "{ not json");
        var damaged = ScannerSettings.Load(path);

        Assert.Equal((@"D:\Game", @"D:\W", @"D:\Coop", @"D:\Out"), (loaded.GameFolder, loaded.WorkshopFolder, loaded.CoopFolder, loaded.SaveFolder));
        Assert.Null(damaged.GameFolder);
        Assert.Null(ScannerSettings.Load(Path.Combine(folder.Path, "missing.json")).GameFolder);
    }

    // ---- The mod list ----

    [Fact]
    public void Installed_mods_come_from_both_folders_by_name_without_the_games_own_modules_and_coop()
    {
        using var root = new TempFolder();
        var game = WriteGame(root.Path, "Native", "SandBox", "Coop", "CoopNightly", "Zeta");
        var workshop = root.Sub("261550");
        WriteMod(Path.Combine(workshop, "111"), "Alpha", "Alpha Mod");
        WriteMod(Path.Combine(workshop, "222"), "Zeta");
        Directory.CreateDirectory(Path.Combine(workshop, "333"));

        var mods = ModFinder.Installed(game, workshop);

        Assert.Equal(new[] { ("Alpha Mod", ModSource.Workshop), ("Zeta", ModSource.Modules), ("Zeta", ModSource.Workshop) },
            mods.Select(mod => (mod.Name, mod.Source)));
        Assert.Equal("v1.2.3", mods[0].Version);
        Assert.Empty(ModFinder.Installed(null, null));
        Assert.Empty(ModFinder.Installed(Path.Combine(root.Path, "gone"), Path.Combine(root.Path, "gone too")));
    }

    [Fact]
    public void A_mod_with_a_broken_submodule_xml_is_still_listed_under_its_folder_name()
    {
        using var root = new TempFolder();
        File.WriteAllText(Path.Combine(root.Sub("Half Download"), "SubModule.xml"), "<Module><Id value=");

        var mod = Assert.Single(ModFinder.InFolder(root.Path, ModSource.Workshop));

        Assert.Equal(("Half Download", "Half Download", string.Empty), (mod.Id, mod.Name, mod.Version));
    }

    [Fact]
    public void An_added_folder_is_a_mod_itself_or_holds_mods_up_to_two_folders_down()
    {
        using var root = new TempFolder();
        WriteMod(root.Sub("Single"), "Single");
        WriteMod(root.Sub("Single", "Inner"), "NotAMod");
        WriteMod(root.Sub("Download", "Mod-1.2", "ModB"), "ModB");
        WriteMod(root.Sub("Download", "ModA"), "ModA");
        WriteMod(root.Sub("Download", "a", "b", "TooDeep"), "TooDeep");

        Assert.Equal(new[] { "Single" }, ModFinder.InAddedFolder(root.Sub("Single")).Select(mod => mod.Id));
        Assert.Equal(new[] { "ModA", "ModB" }, ModFinder.InAddedFolder(root.Sub("Download")).Select(mod => mod.Id));
        Assert.All(ModFinder.InAddedFolder(root.Sub("Download")), mod => Assert.Equal(ModSource.Folder, mod.Source));
        Assert.Empty(ModFinder.InAddedFolder(root.Sub("Nothing")));
        Assert.Empty(ModFinder.InAddedFolder(null));
    }

    // ---- The window's logic ----

    [Fact]
    public void Mods_start_ticked_and_the_search_filters_by_name_or_id()
    {
        using var root = new TempFolder();
        var game = WriteGame(root.Path, "Alpha", "Beta");
        WriteMod(Path.Combine(game, "Modules", "Gamma"), "GammaId", "Third Mod");
        var model = Model(new FakeEngine(), new FakeShell(), new ScannerFolders(game, null, null));

        Assert.Equal(new[] { "Alpha", "Beta", "Third Mod" }, model.VisibleMods.Select(row => row.Name));
        Assert.All(model.VisibleMods, row => Assert.True(row.IsChecked));
        Assert.Equal("3 of 3 ticked", model.TickedText);
        Assert.True(model.CanScan);

        model.SearchText = "gammaid";
        Assert.Equal(new[] { "Third Mod" }, model.VisibleMods.Select(row => row.Name));
        model.SearchText = "BET";
        Assert.Equal(new[] { "Beta" }, model.VisibleMods.Select(row => row.Name));
        model.SearchText = "nothing like it";
        Assert.Empty(model.VisibleMods);
        Assert.Equal("No mod matches the search.", model.ModsEmptyText);
    }

    [Fact]
    public void Tick_none_and_tick_all_take_the_mods_the_search_shows_and_scan_needs_a_tick()
    {
        using var root = new TempFolder();
        var game = WriteGame(root.Path, "Alpha", "Beta");
        var model = Model(new FakeEngine(), new FakeShell(), new ScannerFolders(game, null, null));

        model.SearchText = "alpha";
        model.TickNoneCommand.Execute(null);
        Assert.Equal("1 of 2 ticked", model.TickedText);
        model.SearchText = string.Empty;
        model.TickNoneCommand.Execute(null);
        Assert.False(model.CanScan);
        Assert.False(model.ScanCommand.CanExecute(null));

        model.VisibleMods[1].IsChecked = true;
        Assert.True(model.ScanCommand.CanExecute(null));
        model.TickAllCommand.Execute(null);
        Assert.Equal("2 of 2 ticked", model.TickedText);
    }

    [Fact]
    public void With_no_folders_the_window_says_what_to_do_and_every_action_is_safe()
    {
        var shell = new FakeShell();
        var model = Model(new FakeEngine(), shell, new ScannerFolders(null, null, null));

        Assert.Equal(ScannerViewModel.NotFound, model.GameText);
        Assert.Equal(ScannerViewModel.NotFound, model.WorkshopText);
        Assert.Equal(ScannerViewModel.NotFound, model.CoopText);
        Assert.StartsWith("No mods found.", model.ModsEmptyText, StringComparison.Ordinal);
        Assert.Equal(ScannerViewModel.ResultsHint, model.ResultsEmptyText);
        Assert.False(model.ScanCommand.CanExecute(null));
        Assert.False(model.CopySummaryCommand.CanExecute(null));
        Assert.False(model.SaveCommand.CanExecute(null));
        Assert.False(model.TickAllCommand.CanExecute(null));

        // A closed dialog and a click on a button that is off change nothing.
        model.ChangeGameCommand.Execute(null);
        model.ScanFolderCommand.Execute(null);
        model.CopySummaryCommand.Execute(null);
        model.SaveCommand.Execute(null);
        model.Cancel();
        Assert.Null(shell.Copied);
        Assert.Equal(string.Empty, model.PathProblem);
        Assert.Equal(string.Empty, model.Status);
    }

    [Fact]
    public async Task A_scan_takes_only_the_ticked_mods_and_lists_them_worst_first()
    {
        using var root = new TempFolder();
        var game = WriteGame(root.Path, "Adapter", "Blocked", "Fine", "Skipped", "Unreadable", "Unsure");
        var engine = new FakeEngine
        {
            OnScan = mod => mod.Name switch
            {
                "Adapter" => new ModOutcome(mod, Report(Category.ThinAdapter, true, Sig(SignalKind.StateCall), Sig(SignalKind.DynamicPatch)), null),
                "Blocked" => new ModOutcome(mod, Report(Category.Blocked, false, Sig(SignalKind.SaveSystemPatch)), null),
                "Unreadable" => new ModOutcome(mod, null, "SubModule.xml is damaged"),
                "Unsure" => new ModOutcome(mod, Report(Category.WorksAsIs, true, Sig(SignalKind.UnfollowableCode)), null),
                _ => new ModOutcome(mod, Report(Category.WorksAsIs, false), null),
            },
        };
        var model = Model(engine, new FakeShell(), new ScannerFolders(game, null, @"C:\Coop"));
        model.VisibleMods.Single(row => row.Name == "Skipped").IsChecked = false;

        await model.ScanAsync();

        Assert.Equal(new[] { "Adapter", "Blocked", "Fine", "Unreadable", "Unsure" }, engine.Scanned);
        Assert.Equal(new[] { "Blocked", "Adapter", "Unsure", "Unreadable", "Fine" }, model.Results.Select(row => row.Name));
        Assert.False(model.IsScanning);
        Assert.Equal(5, model.ProgressValue);
        Assert.Equal(5, model.ProgressMax);
        Assert.Equal("5 mods scanned. 1 Blocked, 1 Thin adapter, 1 Unresolved (manual review), 1 Couldn't read, 1 Works as is. 1 with a manual review flag.",
            model.Status);
        Assert.Equal("Blocked", model.SelectedResult!.Name);
        Assert.True(model.HasSelection);
        Assert.Equal(string.Empty, model.Notice);
        Assert.Equal(string.Empty, model.ResultsEmptyText);
        Assert.True(model.CopySummaryCommand.CanExecute(null));
        Assert.True(model.SaveCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_second_scan_starts_from_an_empty_table()
    {
        using var root = new TempFolder();
        var game = WriteGame(root.Path, "Alpha", "Beta");
        var model = Model(new FakeEngine(), new FakeShell(), new ScannerFolders(game, null, @"C:\Coop"));

        await model.ScanAsync();
        model.VisibleMods[0].IsChecked = false;
        await model.ScanAsync();

        Assert.Equal(new[] { "Beta" }, model.Results.Select(row => row.Name));
        Assert.Equal("1 mod scanned. 1 Works as is.", model.Status);
    }

    [Fact]
    public async Task What_the_scan_could_not_check_against_shows_as_a_notice()
    {
        using var root = new TempFolder();
        WriteMod(root.Sub("Loose"), "Loose");
        var shell = new FakeShell();
        shell.Picks.Enqueue(root.Sub("Loose"));
        var engine = new FakeEngine { OnPrepare = () => new ScanContext(CoopCatalogue.None, Array.Empty<string>(), ScanEngine.NoCoopProblem) };
        var model = Model(engine, shell, new ScannerFolders(null, null, null));
        await model.ScanFolderAsync();

        Assert.True(model.HasNotice);
        Assert.Equal(ScanEngine.NoCoopProblem + " " + ScannerViewModel.NoGameProblem, model.Notice);
        Assert.Single(model.Results);
    }

    [Fact]
    public async Task Stop_ends_the_scan_after_the_mod_it_is_on_and_keeps_the_rows_so_far()
    {
        using var root = new TempFolder();
        var game = WriteGame(root.Path, "Alpha", "Beta", "Gamma");
        var engine = new FakeEngine();
        var model = Model(engine, new FakeShell(), new ScannerFolders(game, null, @"C:\Coop"));
        engine.OnScan = mod =>
        {
            Assert.True(model.IsScanning);
            Assert.True(model.CancelCommand.CanExecute(null));
            Assert.False(model.ScanCommand.CanExecute(null));
            Assert.False(model.ChangeGameCommand.CanExecute(null));
            model.Cancel();
            return new ModOutcome(mod, Report(Category.RealWork, false, Sig(SignalKind.RuntimeObject)), null);
        };

        await model.ScanAsync();

        Assert.Equal(new[] { "Alpha" }, engine.Scanned);
        Assert.Equal("Stopped. 1 mod scanned. 1 Real work.", model.Status);
        Assert.False(model.IsScanning);
        Assert.True(model.ScanCommand.CanExecute(null));
        Assert.Single(model.Results);
    }

    [Fact]
    public async Task A_fault_in_the_scan_ends_the_run_with_a_line_and_the_window_can_scan_again()
    {
        using var root = new TempFolder();
        var game = WriteGame(root.Path, "Alpha");
        var engine = new FakeEngine { OnPrepare = () => throw new InvalidOperationException("boom") };
        var model = Model(engine, new FakeShell(), new ScannerFolders(game, null, @"C:\Coop"));

        await model.ScanAsync();

        Assert.Equal("The scan stopped on an error. boom", model.Status);
        Assert.False(model.IsScanning);
        Assert.Empty(model.Results);
        Assert.Equal(ScannerViewModel.ResultsHint, model.ResultsEmptyText);
        Assert.False(model.CopySummaryCommand.CanExecute(null));

        engine.OnPrepare = () => new ScanContext(CoopCatalogue.None, Array.Empty<string>(), null);
        await model.ScanAsync();
        Assert.Single(model.Results);
    }

    [Fact]
    public void A_wrong_pick_changes_nothing_and_a_right_one_is_saved_and_lists_its_mods()
    {
        using var root = new TempFolder();
        var game = WriteGame(root.Path, "Alpha");
        var settingsPath = Path.Combine(root.Path, "settings", "settings.json");
        var settings = new ScannerSettings();
        var shell = new FakeShell();
        var model = new ScannerViewModel(new FakeEngine(), shell, settings, settingsPath,
            saved => ScannerPathFinder.Resolve(saved, null));

        shell.Picks.Enqueue(root.Sub("Not the game"));
        model.ChangeGameCommand.Execute(null);
        Assert.Equal(GameFolderPick.NotBannerlordMessage, model.PathProblem);
        Assert.Equal(ScannerViewModel.NotFound, model.GameText);
        Assert.False(File.Exists(settingsPath));

        shell.Picks.Enqueue(Path.Combine(game, "bin"));
        model.ChangeGameCommand.Execute(null);
        Assert.Equal(string.Empty, model.PathProblem);
        Assert.Equal(game, model.GameText);
        Assert.True(model.HasGame);
        Assert.Equal(new[] { "Alpha" }, model.VisibleMods.Select(row => row.Name));
        Assert.Equal(game, ScannerSettings.Load(settingsPath).GameFolder);

        shell.Picks.Enqueue(root.Sub("No coop here"));
        model.ChangeCoopCommand.Execute(null);
        Assert.Equal(ScannerPathFinder.NotCoopMessage, model.PathProblem);
        shell.Picks.Enqueue(root.Sub("No mods here"));
        model.ChangeWorkshopCommand.Execute(null);
        Assert.Equal(ScannerPathFinder.NotWorkshopMessage, model.PathProblem);
        Assert.Equal(ScannerViewModel.NotFound, model.WorkshopText);
    }

    [Fact]
    public void Each_folder_is_picked_on_its_own_and_listing_again_keeps_the_ticks()
    {
        using var root = new TempFolder();
        var game = WriteGame(root.Path, "Alpha", "Beta");
        var workshop = root.Sub("261550");
        WriteMod(Path.Combine(workshop, "111"), "Gamma");
        WriteMod(root.Sub("My Coop"), "Coop");
        var settings = new ScannerSettings { GameFolder = game };
        var shell = new FakeShell();
        var model = new ScannerViewModel(new FakeEngine(), shell, settings, null,
            saved => ScannerPathFinder.Resolve(saved, null));
        model.VisibleMods.Single(row => row.Name == "Beta").IsChecked = false;

        shell.Picks.Enqueue(workshop);
        model.ChangeWorkshopCommand.Execute(null);
        shell.Picks.Enqueue(root.Sub("My Coop"));
        model.ChangeCoopCommand.Execute(null);

        Assert.Equal((game, workshop, root.Sub("My Coop")), (settings.GameFolder, settings.WorkshopFolder, settings.CoopFolder));
        Assert.Equal((game, workshop, root.Sub("My Coop")), (model.GameText, model.WorkshopText, model.CoopText));
        Assert.Equal(new[] { ("Alpha", true), ("Beta", false), ("Gamma", true) }, model.VisibleMods.Select(row => (row.Name, row.IsChecked)));
    }

    [Fact]
    public async Task Scan_a_folder_runs_only_the_picked_mod_and_keeps_the_installed_selection()
    {
        using var root = new TempFolder();
        var game = WriteGame(root.Path, "Alpha");
        WriteMod(root.Sub("Downloads", "ModB"), "ModB");
        WriteMod(root.Sub("Multiple", "ModC"), "ModC");
        WriteMod(root.Sub("Multiple", "ModD"), "ModD");
        var shell = new FakeShell();
        var settings = new ScannerSettings();
        var engine = new FakeEngine();
        var model = Model(engine, shell, new ScannerFolders(game, null, null), settings);
        model.SearchText = "alpha";

        shell.Picks.Enqueue(root.Sub("Empty"));
        await model.ScanFolderAsync();
        Assert.Equal(ScannerViewModel.NoModInFolder, model.ListProblem);

        shell.Picks.Enqueue(root.Sub("Multiple"));
        await model.ScanFolderAsync();
        Assert.StartsWith("More than one mod found.", model.ListProblem, StringComparison.Ordinal);
        Assert.Empty(engine.Scanned);

        shell.Picks.Enqueue(root.Sub("Downloads"));
        await model.ScanFolderAsync();
        Assert.Equal(string.Empty, model.ListProblem);
        Assert.Equal("alpha", model.SearchText);
        Assert.Equal("Alpha", Assert.Single(model.VisibleMods).Name);
        Assert.True(model.VisibleMods[0].IsChecked);
        Assert.Equal(root.Sub("Downloads"), settings.LastAddedFolder);
        Assert.Equal("ModB", Assert.Single(model.Results).Name);
        Assert.Equal(new[] { "ModB" }, engine.Scanned);
    }

    [Fact]
    public async Task Copy_summary_and_save_results_hand_out_the_last_run()
    {
        using var root = new TempFolder();
        var game = WriteGame(root.Path, "Alpha");
        var shell = new FakeShell();
        var settings = new ScannerSettings();
        var engine = new FakeEngine
        {
            OnPrepare = () => new ScanContext(new CoopCatalogue(new[] { "A::B" }, Array.Empty<string>(), "v0.1.8", 0, 0), Array.Empty<string>(), null),
            OnScan = mod => new ModOutcome(mod, Report(Category.RealWork, true, Sig(SignalKind.RuntimeObject), Sig(SignalKind.UnfollowableCode)), null),
        };
        var model = Model(engine, shell, new ScannerFolders(game, null, @"C:\Coop"), settings);
        await model.ScanAsync();

        model.CopySummaryCommand.Execute(null);
        Assert.Equal("Summary copied.", model.Status);
        Assert.Equal(string.Join(Environment.NewLine,
            "Coop Compat Scanner, 2026-12-02 14:05",
            "Bannerlord: " + game,
            @"Coop: v0.1.8 in C:\Coop",
            "1 mod scanned. 1 Real work. 1 with a manual review flag.",
            "",
            "Real work",
            "  Alpha v1.2.3 (manual review): " + SignalText.Title(SignalKind.RuntimeObject),
            ""), shell.Copied);

        shell.ClipboardBusy = true;
        model.CopySummaryCommand.Execute(null);
        Assert.StartsWith("The summary could not be copied", model.Status, StringComparison.Ordinal);

        var output = root.Sub("out");
        shell.Picks.Enqueue(output);
        model.SaveCommand.Execute(null);
        var json = Path.Combine(output, "coop-compat-scan 2026-12-02 140500.json");
        var text = Path.Combine(output, "coop-compat-scan 2026-12-02 140500.txt");
        Assert.Equal($"Saved {Path.GetFileName(json)} and {Path.GetFileName(text)} in {output}", model.Status);
        Assert.Equal(output, settings.SaveFolder);

        using var saved = JsonDocument.Parse(File.ReadAllText(json));
        var mod = saved.RootElement.GetProperty("Mods")[0];
        Assert.Equal("v0.1.8", saved.RootElement.GetProperty("CoopVersion").GetString());
        Assert.Equal("Real work", mod.GetProperty("Verdict").GetString());
        Assert.True(mod.GetProperty("ManualReview").GetBoolean());
        // The scanner's whole report rides along, as CoopCompatScan --out writes it.
        Assert.Equal("RealWork", mod.GetProperty("Report").GetProperty("Category").GetString());
        Assert.Equal(2, mod.GetProperty("Report").GetProperty("Signals").GetArrayLength());

        var lines = File.ReadAllText(text);
        Assert.Contains("  Verdict: Real work, manual review. Needs new sync.", lines, StringComparison.Ordinal);
        Assert.Contains("  [Manual review] " + SignalText.Title(SignalKind.UnfollowableCode) + " (UnfollowableCode)", lines, StringComparison.Ordinal);
        Assert.Contains("      In: Type::Method", lines, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_save_that_fails_says_why_and_keeps_the_results()
    {
        using var root = new TempFolder();
        var game = WriteGame(root.Path, "Alpha");
        var shell = new FakeShell();
        var model = Model(new FakeEngine(), shell, new ScannerFolders(game, null, null));
        await model.ScanAsync();
        // A file where the folder should be, so the folder can't be made.
        var blocked = Path.Combine(root.Path, "taken");
        File.WriteAllText(blocked, string.Empty);

        shell.Picks.Enqueue(Path.Combine(blocked, "out"));
        model.SaveCommand.Execute(null);

        Assert.StartsWith("The results could not be saved.", model.Status, StringComparison.Ordinal);
        Assert.Single(model.Results);
    }

    // ---- The engine over the real scanner ----

    [Fact]
    public void The_engine_scans_a_real_folder_and_turns_an_unreadable_one_into_an_error()
    {
        using var module = new TempModule("DataOnly");
        using var other = new TempFolder();
        File.WriteAllText(Path.Combine(other.Sub("Broken"), "SubModule.xml"), "<Module><Id value=");
        var engine = new ScanEngine();
        var context = engine.Prepare(null, null);

        var read = engine.Scan(Mod("DataOnly", module.Folder), context);
        var broken = engine.Scan(Mod("Broken", other.Sub("Broken")), context);
        var missing = engine.Scan(Mod("Missing", other.Sub("No xml")), context);

        Assert.Equal(ScanEngine.NoCoopProblem, context.CoopProblem);
        Assert.Empty(context.GameBins);
        Assert.Equal(ScanVerdict.WorksAsIs, new ResultRow(read).Verdict);
        Assert.Equal(SignalText.Title(SignalKind.NoCode), new ResultRow(read).MainReason);
        Assert.Null(broken.Report);
        Assert.False(string.IsNullOrWhiteSpace(broken.Error));
        Assert.Null(missing.Report);
        Assert.Contains("No SubModule.xml", missing.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_coop_folder_that_cant_be_read_is_a_problem_line_and_the_scan_still_runs()
    {
        using var notCoop = new TempModule("NotCoop");
        using var game = new TempFolder();
        game.Sub("Modules", "ModA", "bin", "Win64_Shipping_Client");

        var context = new ScanEngine().Prepare(notCoop.Folder, game.Path);

        Assert.StartsWith("Bannerlord Coop could not be read", context.CoopProblem, StringComparison.Ordinal);
        Assert.Equal(0, context.Coop.Count);
        // The game's own bin folder and one per module, as the command line's --game gives.
        Assert.Equal(2, context.GameBins.Count);
    }

    [Fact]
    public void The_engine_reads_coops_version_and_patches_from_a_coop_folder()
    {
        using var coop = new TempModule("Coop");
        coop.Copy("FixtureMods.dll", coop.ClientBin, asName: "GameInterface.dll");

        var context = new ScanEngine().Prepare(coop.Folder, null);

        Assert.Contains($"{context.Coop.UnresolvedPatches} patch targets", context.CoopProblem);
        Assert.Contains($"{context.Coop.UnreadableBodies} method bodies", context.CoopProblem);
        Assert.Equal("v1", context.Coop.Version);
        Assert.True(context.Coop.Count > 0);
    }

    [Fact]
    public void Overlapping_mod_roots_list_each_folder_once_but_keep_distinct_copies()
    {
        using var root = new TempFolder();
        var game = WriteGame(root.Path, "Alpha");
        var modules = Path.Combine(game, "Modules");
        Assert.Null(ScannerPathFinder.CheckWorkshop(modules, game));
        var both = ModFinder.Installed(game, Path.Combine(modules, "."));
        Assert.Equal(ModSource.Modules, Assert.Single(both).Source);

        WriteMod(root.Sub("Workshop", "Copy"), "Alpha");
        Assert.Equal(2, ModFinder.Installed(game, root.Sub("Workshop")).Count);

        var model = Model(new FakeEngine(), new FakeShell(), new ScannerFolders(game, modules, null));
        Assert.Single(model.VisibleMods).IsChecked = false;
        model.Reload();
        Assert.False(Assert.Single(model.VisibleMods).IsChecked);
    }

    [Fact]
    public async Task Changing_scan_inputs_clears_results_and_disables_export()
    {
        using var root = new TempFolder();
        var game = WriteGame(root.Path, "Alpha");
        var shell = new FakeShell();
        var settings = new ScannerSettings();
        using var coop = new TempModule("Coop");
        shell.Picks.Enqueue(coop.Folder);
        var model = new ScannerViewModel(new FakeEngine(), shell, settings, null,
            saved => new ScannerFolders(game, null, saved.CoopFolder));

        await model.ScanAsync();
        Assert.Single(model.Results);
        model.ChangeCoopCommand.Execute(null);

        Assert.Equal(coop.Folder, model.CoopText);
        Assert.Empty(model.Results);
        Assert.Null(model.SelectedResult);
        Assert.False(model.CopySummaryCommand.CanExecute(null));
        Assert.False(model.SaveCommand.CanExecute(null));
    }

    [Fact]
    public void Export_preserves_earlier_files_and_includes_partial_coverage()
    {
        using var root = new TempFolder();
        const string notice = "Coop patch coverage is incomplete.";
        var run = new RunInfo(new DateTime(2026, 12, 2), null, @"C:\Coop", "v0.1.8", notice);
        var original = ScanExport.Save(root.Path, Array.Empty<ResultRow>(), run);
        File.WriteAllText(original.Text, "Previous export");
        var next = ScanExport.Save(root.Path, Array.Empty<ResultRow>(), run);

        Assert.NotEqual(original, next);
        Assert.Equal("Previous export", File.ReadAllText(original.Text));
        Assert.Contains(@"Coop: v0.1.8 in C:\Coop", File.ReadAllText(next.Text));
        Assert.Contains(notice, File.ReadAllText(next.Text));
        Assert.Contains(notice, File.ReadAllText(next.Json));
        Assert.Empty(Directory.GetDirectories(root.Path));
    }

    [Fact]
    public async Task Scan_finishes_after_queued_results_reach_the_window()
    {
        using var root = new TempFolder();
        var game = WriteGame(root.Path, "Alpha", "Beta");
        using var posted = new System.Collections.Concurrent.BlockingCollection<Action>();
        var shell = new FakeShell { Dispatch = posted.Add };
        var model = Model(new FakeEngine(), shell, new ScannerFolders(game, null, null));

        var scan = model.ScanAsync();
        Assert.True(await Task.Run(() => SpinWait.SpinUntil(() => posted.Count == 5 || scan.IsCompleted,
            TimeSpan.FromSeconds(5))));
        Assert.False(scan.IsCompleted);
        Assert.Empty(model.Results);
        foreach (var action in posted.ToArray()) action();

        await scan.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("2 mods scanned. 2 Works as is.", model.Status);
    }
    [Fact]
    public void The_engine_reports_a_declared_coop_assembly_missing_from_the_client_bin()
    {
        using var coop = new TempModule("Coop");
        coop.Copy("FixtureMods.dll", coop.ClientBin, asName: "GameInterface.dll");
        File.WriteAllText(Path.Combine(coop.Folder, "SubModule.xml"), """
            <Module>
              <Version value="v1"/>
              <SubModules>
                <SubModule><DLLName value="gameinterface.dll"/></SubModule>
                <SubModule><DLLName value="Coop.Missing.dll"/></SubModule>
              </SubModules>
            </Module>
            """);

        var context = new ScanEngine().Prepare(coop.Folder, null);

        Assert.True(context.Coop.Count > 0);
        Assert.Contains("Missing Coop files: Coop.Missing.dll.", context.CoopProblem);
        Assert.DoesNotContain("gameinterface.dll", context.CoopProblem);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_engine_names_missing_coop_dlls_when_the_catalogue_cannot_be_built(bool hasClientBin)
    {
        using var root = new TempFolder();
        if (hasClientBin) Directory.CreateDirectory(ModScanner.ClientBinOf(root.Path));
        File.WriteAllText(Path.Combine(root.Path, "SubModule.xml"), """
            <Module>
              <SubModules>
                <SubModule><DLLName value="Coop.dll"/></SubModule>
              </SubModules>
            </Module>
            """);

        var context = new ScanEngine().Prepare(root.Path, null);

        Assert.Same(CoopCatalogue.None, context.Coop);
        Assert.Contains("Missing Coop files: Coop.dll.", context.CoopProblem);
        Assert.Contains(hasClientBin ? "No Coop patches" : "No Coop bin folder", context.CoopProblem);
    }

    [Fact]
    public void An_unreadable_manifest_does_not_hide_a_missing_coop_bin()
    {
        using var root = new TempFolder();
        File.WriteAllText(Path.Combine(root.Path, "SubModule.xml"), "<Module>");

        var error = Assert.Throws<DirectoryNotFoundException>(() =>
            CoopCatalogue.FromModule(root.Path, Array.Empty<string>()));

        Assert.Contains("No Coop bin folder", error.Message);
        Assert.Contains("SubModule.xml could not be read", error.Message);
    }
}
