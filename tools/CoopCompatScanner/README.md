# Coop Compat Scanner

A Windows window for [CoopCompatScan](../CoopCompatScan/README.md). Pick installed mods or a downloaded folder and
read what the scanner found. It reads mod DLLs without running or changing them.

See the [manual](MANUAL.md) for the window, verdicts and command line.

## Run it

```
dotnet run --project tools\CoopCompatScanner -c Release
```

## What it does

- **Folders.** Bannerlord, Steam's Workshop folder for Bannerlord (`workshop\content\261550`) and Bannerlord Coop are
  found the way the Coop client finds them: Steam's path from the registry, its library list and app manifest, then
  Coop in the game's `Modules` folder before the Workshop item (a CoopNightly counts). Each row has its own Change.
  A pick is checked before it is taken (the Bannerlord folder, a folder with mods in it, a Coop module folder) and
  kept in `%LOCALAPPDATA%\Coodsz\CoopCompatScanner\settings.json`. A kept folder that is gone is looked up again.
- **Mods.** Every mod in the game's `Modules` folder and the Workshop folder, with a tick each and a search box
  (name or module id). The game's own modules and Coop are left out. A mod in both places is listed twice, since
  the copies can differ. Scan a folder checks one downloaded mod immediately. Pick its own folder or an outer folder containing one mod within two levels.
- **Scan.** One Scan button scans the ticked mods one after the other off the window's thread, with a progress bar
  and the mod it is on. Stop ends the run after that mod and keeps the rows so far.
- **Results.** One row per mod, worst first: mod, version, verdict and main reason. The verdict is the scanner's own,
  under the labels of its README: Works as is, Settings sync only, Thin adapter, Real work, Blocked and Unresolved
  (manual review). A Thin adapter, Real work or Blocked mod that also has code the scan could not follow keeps its
  category and shows a manual review tag next to it. A mod whose folder or `SubModule.xml` can't be read gets
  Couldn't read with the error, which is not a verdict.
- **Details.** The selected row shows the verdict's one line meaning, the folder, the DLLs read and every signal:
  what it means in plain words, the scanner's own name for it, the game or Coop member involved, where in the mod it
  was found and, for a change reached from a screen, the chain of methods that leads to it.
- **Copy summary** puts one line per mod on the clipboard. **Save results** writes two files into a folder you pick,
  named by the time of the run: a JSON file with each mod's full scanner report (the same report `CoopCompatScan
  --out` writes) and a text file with the summary and every signal.

Without Coop the scan still runs, and a line under the table says clashes with Coop's own patches were not checked.
Without Bannerlord it says calls into the game's own code were not followed.

## Look at it without opening it

```
tools\CoopCompatScanner\bin\Release\net8.0-windows\CoopCompatScanner.exe --render <folder>
```

writes `empty.png` (nothing found), `ready.png` (mods listed) and `results.png` (after a scan, one row selected)
into the folder and exits with 0. No window opens. It draws the real view over the real logic, with made up mods: a
sample `Modules` folder it writes under `<folder>\sample` and fixed reports, so no real mod, game or Steam folder is
read. On a failure it exits with 1 and writes `render-error.txt` there.

## Screenshots

The renders use sample mods and sample paths.

![Empty scanner](screenshots/empty.png)
The scanner before it finds any folders or mods.

![Ready to scan](screenshots/ready.png)
Sample mods are selected and ready to scan.

![Scan results](screenshots/results.png)
Sample verdicts and the details for a selected mod.

## Code

The logic has no WPF in it (`ScannerPaths.cs`, `ModFinder.cs`, `Verdicts.cs`, `ScanEngine.cs`, `ScanResults.cs`,
`ScannerViewModel.cs`) and is tested in `tests\BannerlordCoopLauncher.Tests\CoopCompatScannerTests.cs`, which
compiles those files itself. The window (`MainWindow`, `ScannerView`) only binds to it and uses the Keep colours and
styles of the other tools (`src\CoodszHost\Keep`).
