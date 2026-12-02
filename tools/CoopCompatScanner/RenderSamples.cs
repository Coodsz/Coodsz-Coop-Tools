using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CoopCompatScan;

namespace CoopCompatScanner;

/// <summary>
/// Draws the window's states into PNG files without opening a window (<c>CoopCompatScanner --render &lt;folder&gt;</c>),
/// so a change to the layout can be looked at from a script. The view runs on the real logic over made up mods: a
/// sample Modules folder written under the output folder and an engine that hands back fixed reports. No real mod,
/// game or Steam folder is read.
/// </summary>
internal static class RenderSamples
{
    private const int Width = 1240;
    private const int Height = 800;

    /// <summary>Writes empty.png, ready.png and results.png into the folder. 0 when all three were written, else 1.</summary>
    internal static int Run(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var shell = new QuietShell();

            // Nothing found on this PC: no folders, no mods.
            var empty = new ScannerViewModel(new SampleEngine(), shell, new ScannerSettings(), null, _ => new ScannerFolders(null, null, null));
            Save(empty, Path.Combine(folder, "empty.png"));

            // Mods listed, nothing scanned yet.
            var folders = WriteSampleMods(Path.Combine(folder, "sample"));
            var ready = new ScannerViewModel(new SampleEngine(), shell, new ScannerSettings(), null, _ => folders);
            Save(ready, Path.Combine(folder, "ready.png"));

            // After a scan, with the first row selected.
            var results = new ScannerViewModel(new SampleEngine(), shell, new ScannerSettings(), null, _ => folders);
            WaitFor(results.ScanAsync());
            results.SelectedResult = results.Results.FirstOrDefault(row => row.NeedsReview) ?? results.SelectedResult;
            Save(results, Path.Combine(folder, "results.png"));
            return 0;
        }
        // Whatever stops the drawing (a file, a XAML fault), a script only sees the exit code: a WinExe has no console.
        // So every failure ends here and is written to a file next to the pictures.
        catch (Exception e)
        {
            try
            {
                File.WriteAllText(Path.Combine(folder, "render-error.txt"), e.ToString());
            }
            catch (Exception inner) when (inner is IOException or UnauthorizedAccessException)
            {
            }
            return 1;
        }
    }

    /// <summary>Lays the view out at the window's size, lets its bindings settle and writes it as a PNG.</summary>
    private static void Save(ScannerViewModel model, string path)
    {
        var view = new ScannerView { DataContext = model, Width = Width, Height = Height };
        view.Measure(new Size(Width, Height));
        view.Arrange(new Rect(0, 0, Width, Height));
        Settle();
        view.UpdateLayout();

        var bitmap = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(view);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    /// <summary>Runs everything queued on this thread (bindings, layout, list rows) before going on.</summary>
    private static void Settle() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    /// <summary>Keeps this thread's queue running until the task is done, as an open window would.</summary>
    private static void WaitFor(Task task)
    {
        var frame = new DispatcherFrame();
        task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
        Settle();
        task.GetAwaiter().GetResult();
    }

    /// <summary>Runs posted actions on this thread's queue and has no dialogs.</summary>
    private sealed class QuietShell : IScannerShell
    {
        private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;

        public string? PickFolder(string title, string? startFolder) => null;

        public bool CopyText(string text) => true;

        public void Post(Action action) => _dispatcher.BeginInvoke(action);
    }

    private static readonly (string Id, string Name, string Version)[] SampleMods =
    {
        ("SampleBanners", "Sample Banners", "v1.2.0"),
        ("SampleBattleSpeed", "Sample Battle Speed", "v2.0.1"),
        ("SampleKingdoms", "Sample Kingdoms", "v1.4.3"),
        ("SampleGarrisons", "Sample Garrisons", "v4.1.0"),
        ("SampleSaveTools", "Sample Save Tools", "v0.9.2"),
        ("SampleReflection", "Sample Reflection Tweaks", "v1.0.0"),
        ("SampleArmory", "Sample Armory", "v3.3.0"),
        ("SampleBroken", "Sample Broken Download", "v1.0.0"),
    };

    /// <summary>A Bannerlord folder with one module folder per sample mod (a SubModule.xml each, no DLLs).</summary>
    private static ScannerFolders WriteSampleMods(string root)
    {
        var game = Path.Combine(root, "Mount & Blade II Bannerlord");
        foreach (var (id, name, version) in SampleMods)
        {
            var folder = Path.Combine(game, "Modules", id);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "SubModule.xml"),
                $"<Module><Name value=\"{name}\"/><Id value=\"{id}\"/><Version value=\"{version}\"/></Module>");
        }
        return new ScannerFolders(game, Path.Combine(root, "workshop", "content", "261550"), Path.Combine(game, "Modules", "Coop"));
    }

    /// <summary>Hands back a fixed report per sample mod, one for each verdict the table can show.</summary>
    private sealed class SampleEngine : IScanEngine
    {
        public ScanContext Prepare(string? coopFolder, string? gameFolder) => new(
            new CoopCatalogue(new[] { "TaleWorlds.CampaignSystem.Hero::AddSkillXp" }, Array.Empty<string>(), "v0.1.8", 0, 0),
            Array.Empty<string>(), null);

        public ModOutcome Scan(ModEntry mod, ScanContext context) => mod.Id switch
        {
            "SampleBanners" => Report(mod, Category.WorksAsIs, false,
                new Signal(SignalKind.UiType, "SampleBanners.BannerEditorVM", "view model")),
            "SampleBattleSpeed" => Report(mod, Category.SettingsSyncOnly, false,
                new Signal(SignalKind.McmSettings, "SampleBattleSpeed.Settings", "MCM settings class")),
            "SampleArmory" => Report(mod, Category.ThinAdapter, false,
                new Signal(SignalKind.ClientInitiatedWrite, "SampleArmory.ArmoryVM::ExecuteBuy", "TaleWorlds.CampaignSystem.Hero::ChangeHeroGold",
                    new[] { "SampleArmory.ArmoryVM::ExecuteBuy", "SampleArmory.Shop::Buy" }),
                new Signal(SignalKind.ConfigFile, "SampleArmory.Config::Load", "reads armory.json")),
            "SampleGarrisons" => Report(mod, Category.ThinAdapter, true,
                new Signal(SignalKind.StateHarmonyTarget, "SampleGarrisons.Patches.WagePatch::Postfix", "TaleWorlds.CampaignSystem.Party.MobileParty::get_TotalWage"),
                new Signal(SignalKind.SavedState, "SampleGarrisons.GarrisonBehavior::SyncData", "saves behaviour data"),
                new Signal(SignalKind.UnfollowableCode, "SampleGarrisons.Reflect::Call", "calls a method by a name built at runtime"),
                new Signal(SignalKind.McmSettings, "SampleGarrisons.Settings", "MCM settings class")),
            "SampleKingdoms" => Report(mod, Category.RealWork, false,
                new Signal(SignalKind.CustomDecision, "SampleKingdoms.Decisions.FoundKingdomDecision", "TaleWorlds.CampaignSystem.Election.KingdomDecision"),
                new Signal(SignalKind.RuntimeObject, "SampleKingdoms.KingdomFactory::Create", "TaleWorlds.CampaignSystem.Kingdom::CreateKingdom"),
                new Signal(SignalKind.CoopPatchOrder, "SampleKingdoms.Patches.XpPatch::Postfix", "Coop also patches TaleWorlds.CampaignSystem.Hero::AddSkillXp")),
            "SampleSaveTools" => Report(mod, Category.Blocked, false,
                new Signal(SignalKind.SaveSystemPatch, "SampleSaveTools.Patches.SavePatch::Prefix", "TaleWorlds.SaveSystem.SaveManager::Save")),
            "SampleReflection" => Report(mod, Category.WorksAsIs, true,
                new Signal(SignalKind.DynamicPatch, "SampleReflection.SubModule::OnSubModuleLoad", "PatchProcessor patch with a target in a variable")),
            _ => new ModOutcome(mod, null, "SubModule.xml could not be read. The file ends in the middle of an element."),
        };

        private static ModOutcome Report(ModEntry mod, Category category, bool review, params Signal[] signals) => new(mod,
            new ScanReport(mod.Id, mod.Name, mod.Version, category, review,
                new[] { new ScannedFile(mod.Id + ".dll", new string('0', 64), true) }, new[] { "0Harmony.dll" }, signals, "v0.1.8", 1),
            null);
    }
}
