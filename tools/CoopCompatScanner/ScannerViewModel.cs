using System.IO;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using BannerlordCoopLauncher.Core.Steam;

namespace CoopCompatScanner;

/// <summary>What the window's logic needs from the window itself, so the logic runs in tests without one.</summary>
public interface IScannerShell
{
    /// <summary>Asks for a folder. Null when the dialog was closed without a pick.</summary>
    string? PickFolder(string title, string? startFolder);

    /// <summary>Puts text on the clipboard. False when the clipboard is busy.</summary>
    bool CopyText(string text);

    /// <summary>Runs an action on the window's thread, in the order posted.</summary>
    void Post(Action action);
}

/// <summary>Base for objects the window binds to.</summary>
public abstract class Observable : INotifyPropertyChanged
{
    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Sets a field and tells the window when the value changed. True when it did.</summary>
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Changed(name);
        return true;
    }

    /// <summary>Tells the window a property changed.</summary>
    protected void Changed([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>A button's action with its on or off rule.</summary>
public sealed class RelayCommand : ICommand
{
    private readonly Action _run;
    private readonly Func<bool> _can;

    /// <summary>A command that runs <paramref name="run"/> while <paramref name="can"/> allows it (always, when left out).</summary>
    public RelayCommand(Action run, Func<bool>? can = null)
    {
        _run = run;
        _can = can ?? (() => true);
    }

    /// <inheritdoc />
    public event EventHandler? CanExecuteChanged;

    /// <inheritdoc />
    public bool CanExecute(object? parameter) => _can();

    /// <inheritdoc />
    public void Execute(object? parameter)
    {
        if (_can()) _run();
    }

    /// <summary>Makes the button ask again whether it is on.</summary>
    public void Refresh() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>One mod in the list, with its tick.</summary>
public sealed class ModRow : Observable
{
    private bool _isChecked;

    /// <summary>A row for a mod, ticked or not.</summary>
    public ModRow(ModEntry mod, bool isChecked)
    {
        Mod = mod;
        _isChecked = isChecked;
    }

    /// <summary>The mod.</summary>
    public ModEntry Mod { get; }

    /// <summary>The mod's name.</summary>
    public string Name => Mod.Name;

    /// <summary>The mod's version, or empty.</summary>
    public string Version => Mod.Version;

    /// <summary>Where the mod was found, in words.</summary>
    public string SourceText => ResultRow.SourceLabel(Mod.Source);

    /// <summary>The mod's folder, shown as the row's hover tip.</summary>
    public string Folder => Mod.Folder;

    /// <summary>True when the next scan takes this mod.</summary>
    public bool IsChecked
    {
        get => _isChecked;
        set => Set(ref _isChecked, value);
    }
}

/// <summary>
/// Everything the Coop Compat Scanner window shows and does, with no WPF in it: the three folders, the mod list with
/// its ticks and search, the scan with its progress, the results and their export.
/// </summary>
public sealed class ScannerViewModel : Observable
{
    /// <summary>Shown in a path row whose folder was not found.</summary>
    public const string NotFound = "Not found. Click Change to pick it.";

    /// <summary>Shown when Scan a folder got a folder without a mod in it.</summary>
    public const string NoModInFolder = "No mod found in that folder. A mod's folder has a SubModule.xml in it.";

    /// <summary>Shown in place of the results before the first scan.</summary>
    public const string ResultsHint = "Tick the mods to check, then click Scan.";

    /// <summary>Shown under the results when Bannerlord was not found.</summary>
    public const string NoGameProblem = "Bannerlord was not found, so calls into the game's own code were not followed.";

    private readonly IScanEngine _engine;
    private readonly IScannerShell _shell;
    private readonly ScannerSettings _settings;
    private readonly string? _settingsPath;
    private readonly Func<ScannerSettings, ScannerFolders> _resolve;
    private readonly Func<DateTime> _now;
    private readonly List<ModRow> _mods = new();

    private ScannerFolders _folders = new(null, null, null);
    private CancellationTokenSource? _cancel;
    private RunInfo? _run;
    private string _searchText = string.Empty;
    private string _pathProblem = string.Empty;
    private string _listProblem = string.Empty;
    private string _status = string.Empty;
    private string _notice = string.Empty;
    private bool _isScanning;
    private int _progressValue;
    private int _progressMax = 1;
    private ResultRow? _selectedResult;

    /// <summary>The window's logic over a scan engine, the window's own services and the saved folder picks.</summary>
    /// <param name="engine">Runs the scan.</param>
    /// <param name="shell">The window's dialogs, clipboard and thread.</param>
    /// <param name="settings">The saved folder picks.</param>
    /// <param name="settingsPath">Where the picks are saved, or null to keep them for this run only.</param>
    /// <param name="resolve">Finds the three folders from the picks; Steam's own lookup when left out.</param>
    /// <param name="now">The clock, for the time on a summary.</param>
    public ScannerViewModel(IScanEngine engine, IScannerShell shell, ScannerSettings settings, string? settingsPath,
        Func<ScannerSettings, ScannerFolders>? resolve = null, Func<DateTime>? now = null)
    {
        _engine = engine;
        _shell = shell;
        _settings = settings;
        _settingsPath = settingsPath;
        _resolve = resolve ?? ScannerPathFinder.Resolve;
        _now = now ?? (() => DateTime.Now);

        ChangeGameCommand = new RelayCommand(ChangeGame, () => !IsScanning);
        ChangeWorkshopCommand = new RelayCommand(ChangeWorkshop, () => !IsScanning);
        ChangeCoopCommand = new RelayCommand(ChangeCoop, () => !IsScanning);
        ScanFolderCommand = new RelayCommand(ScanFolder, () => !IsScanning);
        TickAllCommand = new RelayCommand(() => TickVisible(true), () => !IsScanning && VisibleMods.Count > 0);
        TickNoneCommand = new RelayCommand(() => TickVisible(false), () => !IsScanning && VisibleMods.Count > 0);
        ScanCommand = new RelayCommand(ScanSelection, () => CanScan);
        CancelCommand = new RelayCommand(Cancel, () => IsScanning);
        CopySummaryCommand = new RelayCommand(CopySummary, () => HasResults && !IsScanning);
        SaveCommand = new RelayCommand(SaveResults, () => HasResults && !IsScanning);
        Reload();
    }

    /// <summary>Picks the Bannerlord folder.</summary>
    public RelayCommand ChangeGameCommand { get; }

    /// <summary>Picks the Workshop folder.</summary>
    public RelayCommand ChangeWorkshopCommand { get; }

    /// <summary>Picks the Coop folder.</summary>
    public RelayCommand ChangeCoopCommand { get; }

    /// <summary>Scans one picked mod folder.</summary>
    public RelayCommand ScanFolderCommand { get; }

    /// <summary>Ticks every mod the search shows.</summary>
    public RelayCommand TickAllCommand { get; }

    /// <summary>Unticks every mod the search shows.</summary>
    public RelayCommand TickNoneCommand { get; }

    /// <summary>Scans the ticked mods.</summary>
    public RelayCommand ScanCommand { get; }

    /// <summary>Stops a running scan after the mod it is on.</summary>
    public RelayCommand CancelCommand { get; }

    /// <summary>Copies the summary.</summary>
    public RelayCommand CopySummaryCommand { get; }

    /// <summary>Saves the results as a JSON and a text file.</summary>
    public RelayCommand SaveCommand { get; }

    /// <summary>The Bannerlord folder, or the not found line.</summary>
    public string GameText => _folders.Game ?? NotFound;

    /// <summary>The Workshop folder, or the not found line.</summary>
    public string WorkshopText => _folders.Workshop ?? NotFound;

    /// <summary>The Coop folder, or the not found line.</summary>
    public string CoopText => _folders.Coop ?? NotFound;

    /// <summary>True when the Bannerlord folder was found.</summary>
    public bool HasGame => _folders.Game != null;

    /// <summary>True when the Workshop folder was found.</summary>
    public bool HasWorkshop => _folders.Workshop != null;

    /// <summary>True when the Coop folder was found.</summary>
    public bool HasCoop => _folders.Coop != null;

    /// <summary>Why the last folder pick was not taken, or empty.</summary>
    public string PathProblem
    {
        get => _pathProblem;
        private set => Set(ref _pathProblem, value);
    }

    /// <summary>The mods the search shows.</summary>
    public ObservableCollection<ModRow> VisibleMods { get; } = new();

    /// <summary>The search box: shows the mods whose name or id holds this text.</summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (Set(ref _searchText, value ?? string.Empty)) ApplySearch();
        }
    }

    /// <summary>What the list says when it shows no mod, or empty.</summary>
    public string ModsEmptyText =>
        VisibleMods.Count > 0 ? string.Empty
        : _mods.Count > 0 ? "No mod matches the search."
        : "No mods found. Check the folders above, or click Scan a folder for a mod you downloaded.";

    /// <summary>How many mods are ticked, such as "3 of 12 ticked".</summary>
    public string TickedText => $"{_mods.Count(mod => mod.IsChecked)} of {_mods.Count} ticked";

    /// <summary>Why a picked folder could not be scanned, or empty.</summary>
    public string ListProblem
    {
        get => _listProblem;
        private set => Set(ref _listProblem, value);
    }

    /// <summary>True while a scan runs.</summary>
    public bool IsScanning
    {
        get => _isScanning;
        private set
        {
            if (!Set(ref _isScanning, value)) return;
            Changed(nameof(IsIdle));
            RefreshCommands();
        }
    }

    /// <summary>True while no scan runs, so the list and the folders can change.</summary>
    public bool IsIdle => !IsScanning;

    /// <summary>True when Scan has something to do.</summary>
    public bool CanScan => !IsScanning && _mods.Any(mod => mod.IsChecked);

    /// <summary>How many mods of the running scan are done.</summary>
    public int ProgressValue
    {
        get => _progressValue;
        private set => Set(ref _progressValue, value);
    }

    /// <summary>How many mods the running scan takes.</summary>
    public int ProgressMax
    {
        get => _progressMax;
        private set => Set(ref _progressMax, value);
    }

    /// <summary>The line under the buttons: what the scan is doing, or how the last action went.</summary>
    public string Status
    {
        get => _status;
        private set => Set(ref _status, value);
    }

    /// <summary>What the last scan could not check against (no Coop, no game), or empty.</summary>
    public string Notice
    {
        get => _notice;
        private set
        {
            if (Set(ref _notice, value)) Changed(nameof(HasNotice));
        }
    }

    /// <summary>True when there is a notice to show.</summary>
    public bool HasNotice => Notice.Length > 0;

    /// <summary>The results, worst first.</summary>
    public ObservableCollection<ResultRow> Results { get; } = new();

    /// <summary>True when the table has rows.</summary>
    public bool HasResults => Results.Count > 0;

    /// <summary>What the results area says while the table is empty, or empty.</summary>
    public string ResultsEmptyText => HasResults ? string.Empty : IsScanning ? "Scanning..." : ResultsHint;

    /// <summary>The row whose details show.</summary>
    public ResultRow? SelectedResult
    {
        get => _selectedResult;
        set
        {
            if (Set(ref _selectedResult, value)) Changed(nameof(HasSelection));
        }
    }

    /// <summary>True when a row is selected.</summary>
    public bool HasSelection => SelectedResult != null;

    /// <summary>Finds the folders again and lists their mods. Ticks are kept.</summary>
    public void Reload()
    {
        var previous = _folders;
        _folders = _resolve(_settings);
        if (!string.Equals(previous.Game, _folders.Game, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(previous.Coop, _folders.Coop, StringComparison.OrdinalIgnoreCase))
        {
            ClearResults();
            Status = string.Empty;
        }
        foreach (var name in new[] { nameof(GameText), nameof(WorkshopText), nameof(CoopText), nameof(HasGame), nameof(HasWorkshop), nameof(HasCoop) })
            Changed(name);

        var ticks = _mods.ToDictionary(row => ModFinder.FolderKey(row.Mod.Folder), row => row.IsChecked, StringComparer.OrdinalIgnoreCase);
        foreach (var row in _mods) row.PropertyChanged -= OnRowChanged;
        _mods.Clear();
        foreach (var mod in ModFinder.Installed(_folders.Game, _folders.Workshop))
            AddRow(mod, !ticks.TryGetValue(ModFinder.FolderKey(mod.Folder), out var ticked) || ticked);
        ApplySearch();
    }

    private void AddRow(ModEntry mod, bool ticked)
    {
        var row = new ModRow(mod, ticked);
        row.PropertyChanged += OnRowChanged;
        _mods.Add(row);
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ModRow.IsChecked)) return;
        Changed(nameof(TickedText));
        RefreshCommands();
    }

    private void ApplySearch()
    {
        var search = SearchText.Trim();
        VisibleMods.Clear();
        foreach (var row in _mods.Where(row => search.Length == 0
                     || row.Mod.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                     || row.Mod.Id.Contains(search, StringComparison.OrdinalIgnoreCase)))
            VisibleMods.Add(row);
        Changed(nameof(ModsEmptyText));
        Changed(nameof(TickedText));
        RefreshCommands();
    }

    private void TickVisible(bool ticked)
    {
        foreach (var row in VisibleMods) row.IsChecked = ticked;
    }

    private void ChangeGame() => Change("Pick the Bannerlord folder", _folders.Game, ScannerPathFinder.CheckGame,
        GameFolderPick.NotBannerlordMessage, folder => _settings.GameFolder = folder);

    private void ChangeWorkshop() => Change("Pick Steam's Workshop folder for Bannerlord (261550)", _folders.Workshop,
        picked => ScannerPathFinder.CheckWorkshop(picked, _folders.Game), ScannerPathFinder.NotWorkshopMessage, folder => _settings.WorkshopFolder = folder);

    private void ChangeCoop() => Change("Pick the Bannerlord Coop folder", _folders.Coop, ScannerPathFinder.CheckCoop,
        ScannerPathFinder.NotCoopMessage, folder => _settings.CoopFolder = folder);

    /// <summary>One Change click: ask, check the pick, keep it and list the mods again. A wrong pick changes nothing.</summary>
    private void Change(string title, string? current, Func<string?, string?> check, string problem, Action<string> keep)
    {
        var picked = _shell.PickFolder(title, current);
        if (picked is null) return;
        var folder = check(picked);
        if (folder is null)
        {
            PathProblem = problem;
            return;
        }
        keep(folder);
        SaveSettings();
        Reload();
    }

    private void ClearResults()
    {
        _run = null;
        Results.Clear();
        SelectedResult = null;
        Notice = string.Empty;
        ResultsChanged();
    }

    private void SaveSettings() =>
        PathProblem = _settingsPath is null || _settings.Save(_settingsPath)
            ? string.Empty
            : "The folder choice could not be saved. It lasts until this window closes.";

    private async void ScanFolder() => await ScanFolderAsync();

    private async void ScanSelection() => await ScanAsync();

    /// <summary>Picks a folder and scans its single mod without changing the installed mod selection.</summary>
    public async Task ScanFolderAsync()
    {
        if (IsScanning) return;
        var picked = _shell.PickFolder("Pick a mod folder", _settings.LastAddedFolder);
        if (picked is null) return;
        var found = ModFinder.InAddedFolder(picked);
        if (found.Count != 1)
        {
            ListProblem = found.Count == 0 ? NoModInFolder : "More than one mod found. Pick the folder for the mod you want to scan.";
            return;
        }
        ListProblem = string.Empty;
        _settings.LastAddedFolder = picked;
        SaveSettings();
        await RunScanAsync(found);
    }

    /// <summary>Scans the ticked installed mods.</summary>
    public async Task ScanAsync()
    {
        if (!CanScan) return;
        await RunScanAsync(_mods.Where(row => row.IsChecked).Select(row => row.Mod).ToList());
    }

    private async Task RunScanAsync(IReadOnlyList<ModEntry> mods)
    {
        var folders = _folders;
        using var cancel = new CancellationTokenSource();
        _cancel = cancel;
        StartScan(mods.Count, folders);
        var (context, failure) = await Task.Run(() => ScanAll(mods, folders, cancel.Token));

        var posted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _shell.Post(posted.SetResult);
        await posted.Task;
        FinishScan(folders, context, failure, cancel.IsCancellationRequested);
    }

    private void StartScan(int count, ScannerFolders folders)
    {
        ClearResults();
        ProgressValue = 0;
        ProgressMax = count;
        Status = folders.Coop is null ? "Starting..." : "Reading Bannerlord Coop...";
        IsScanning = true;
        ResultsChanged();
    }

    private (ScanContext? Context, string? Failure) ScanAll(
        IReadOnlyList<ModEntry> mods, ScannerFolders folders, CancellationToken token)
    {
        ScanContext? context = null;
        try
        {
            context = _engine.Prepare(folders.Coop, folders.Game);
            for (var i = 0; i < mods.Count && !token.IsCancellationRequested; i++)
            {
                var (mod, index) = (mods[i], i);
                _shell.Post(() =>
                {
                    if (!token.IsCancellationRequested) Status = $"Scanning {index + 1} of {mods.Count}. {mod.Name}";
                });
                var row = new ResultRow(_engine.Scan(mod, context));
                _shell.Post(() =>
                {
                    AddResult(row);
                    ProgressValue = index + 1;
                });
            }
            return (context, null);
        }
        catch (Exception e)
        {
            return (context, e.Message);
        }
    }

    private void FinishScan(ScannerFolders folders, ScanContext? context, string? failure, bool stopped)
    {
        _cancel = null;
        IsScanning = false;
        if (context != null)
        {
            var gameProblem = context.GameProblem ?? (folders.Game is null ? NoGameProblem : null);
            _run = new RunInfo(_now(), folders.Game, folders.Coop, context.Coop.Version, context.CoopProblem, gameProblem);
            Notice = string.Join(" ", new[] { context.CoopProblem, gameProblem }.Where(line => line != null));
        }
        var counts = ScanExport.Counts(Results);
        Status = failure != null ? "The scan stopped on an error. " + failure : stopped ? "Stopped. " + counts : counts;
        SelectedResult ??= Results.FirstOrDefault();
        ResultsChanged();
    }

    /// <summary>Puts a row in its place: worst answer first, then by name.</summary>
    private void AddResult(ResultRow row)
    {
        var at = 0;
        while (at < Results.Count && ResultRow.Order.Compare(Results[at], row) <= 0) at++;
        Results.Insert(at, row);
        ResultsChanged();
    }

    private void ResultsChanged()
    {
        Changed(nameof(HasResults));
        Changed(nameof(ResultsEmptyText));
        RefreshCommands();
    }

    /// <summary>Asks a running scan to stop. It ends after the mod it is on.</summary>
    public void Cancel()
    {
        if (_cancel is null) return;
        _cancel.Cancel();
        Status = "Stopping after this mod...";
    }

    private void CopySummary()
    {
        if (_run is null) return;
        Status = _shell.CopyText(ScanExport.Summary(Results, _run))
            ? "Summary copied."
            : "The summary could not be copied because the clipboard is in use. Try again.";
    }

    private void SaveResults()
    {
        if (_run is null) return;
        var folder = _shell.PickFolder("Pick a folder for the results", _settings.SaveFolder);
        if (folder is null) return;
        try
        {
            var (json, text) = ScanExport.Save(folder, Results, _run);
            _settings.SaveFolder = folder;
            SaveSettings();
            Status = $"Saved {Path.GetFileName(json)} and {Path.GetFileName(text)} in {folder}";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Status = "The results could not be saved. " + e.Message;
        }
    }

    private void RefreshCommands()
    {
        Changed(nameof(CanScan));
        foreach (var command in new[]
                 {
                     ChangeGameCommand, ChangeWorkshopCommand, ChangeCoopCommand, ScanFolderCommand, TickAllCommand, TickNoneCommand,
                     ScanCommand, CancelCommand, CopySummaryCommand, SaveCommand,
                 })
            command.Refresh();
    }
}
