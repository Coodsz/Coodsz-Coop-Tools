# Coop Compat Scanner manual

Coop Compat Scanner reads the DLLs and module information for Bannerlord mods. It looks for things that might affect Coop, including campaign changes, saved data, MCM settings and Harmony patches. It never runs or changes a mod.

## What you need

- A 64 bit Windows PC with the [.NET 8 Desktop Runtime for Windows x64](https://dotnet.microsoft.com/en-us/download/dotnet/8.0). The Desktop Runtime also covers the command line tool. The SDK is only needed to build from source.
- Bannerlord 1.5.7 with Bannerlord Coop 0.1.8 installed.
- At least one installed or extracted mod. The mod folder contains `SubModule.xml`.

## Scan in the window

1. Extract the entire ZIP to a folder. Keep the files together and open `CoopCompatScanner.exe`.
2. Check the **Bannerlord**, **Workshop mods** and **Bannerlord Coop** paths. The scanner looks them up through Steam. Use **Change** beside a path to pick a different folder. It remembers valid picks. **Bannerlord** is the game folder, **Workshop mods** is Steam's `workshop\content\261550` folder, and **Bannerlord Coop** is the Coop module folder with `SubModule.xml`.

   ![Scanner with no paths or mods found](screenshots/empty.png)

   Sample empty window. Use **Change** if a path was not found.

3. In **Search mods**, type a mod name or module ID to narrow the list. Tick the mods you want. The installed mods start ticked. **Tick none** and **Tick all** apply to the visible list, and hiding a ticked mod with search keeps it selected. Use **Scan a folder** to pick and scan one extracted mod directly without changing the installed selection.

   ![Scanner with sample mods selected](screenshots/ready.png)

   Sample mods ready to scan.

4. Click **Scan** for the ticked installed mods. The window shows which mod it is reading. **Stop** lets the current mod finish and keeps any results already collected.
5. Read **Mod**, **Version**, **Verdict** and **Main reason** in the table. Select a row for the meaning, files and every finding. For a flagged method, the detail pane shows where the scanner found it and what the method might affect.

   ![Scanner showing sample verdicts and details](screenshots/results.png)

   Sample results with a mod selected in the detail pane.

6. Use **Copy summary** to copy one line per mod with the verdict and main reason. Use **Save results** to pick a folder for the full JSON and readable text reports.

## What the verdicts mean

- **Works as is.** The scan found nothing that needs Coop syncing or a patch. Install the same mod version on the server and every player, then test it in game.
- **Settings sync only.** The scanner found MCM settings that can differ between machines. Match each player's settings to the host's, or sync the settings, then test the affected features.
- **Thin adapter.** The mod's logic can work, but it runs in the wrong place or touches state that needs an adapter. Look at the flagged methods and write the smallest adapter that puts the action on the right side.
- **Real work.** The mod adds or changes game state that needs new syncing in Coop. Use the flagged types and methods to work out what the host must send and what players must receive.
- **Blocked.** A patch clashes with how Coop works, for example by taking over a save method. Resolve the clash before using the mod in Coop.
- **Unresolved (manual review).** The scanner could not follow code in a mod it would otherwise rate Works as is or Settings sync only. Read the flagged code by hand and test the affected feature.

A **manual review** tag can also appear beside Thin adapter, Real work or Blocked. The verdict describes the work the scanner could see. Check the flagged code by hand for anything it missed.

**Couldn't read** means the scanner could not produce a report for the folder. Read the error in the details and check the module files before retrying.

**Coop patch coverage is incomplete** means some Coop patch targets or method bodies could not be read, or some declared DLLs are missing. The scanner can still check the patches it found. Check any overlap by hand for the unreadable targets.

## Use the command line

Open PowerShell in the extracted folder. The example paths are placeholders. Replace them with your game and mod folders.

### Scan one or more mods

```powershell
.\CoopCompatScan.exe scan "C:\Mods\ExampleMod" --coop "C:\Games\Bannerlord\Modules\Coop" --game "C:\Games\Bannerlord" --out ".\scan-results"
```

Put more mod folders after `scan` to scan them in one run. The command prints each verdict and its main findings. With `--out` it writes one `<module id>.json` per mod, with the findings, scanned files and hashes, and the Coop version when available. A folder that cannot be read is reported and skipped so the other scans can finish.

### Check the scanner against known mods

```powershell
.\CoopCompatScan.exe calibrate ".\known-mods.json" --mods "C:\Games\Bannerlord\Modules" "C:\SteamLibrary\steamapps\workshop\content\261550" --coop "C:\Games\Bannerlord\Modules\Coop" --game "C:\Games\Bannerlord" --out ".\calibration"
```

`calibrate` checks the mods it finds from the supplied list against their known verdict ranges. It reports **Pass**, **Over** (more conservative than expected), **Review** (within range but needs manual review), **Fail**, **Missing** or **Error**. With `--out` it writes `calibration.json`.

### Flags and exit codes

- `--coop <folder>` reads Coop's patches and types from the module folder. Leaving it out skips the patch overlap check.
- `--game <folder>` lets the scanner follow references into Bannerlord and check game method bodies. Leaving it out limits those checks.
- `--out <folder>` saves the JSON reports. Leaving it out prints results only.
- `--mods <folder>...` tells `calibrate` where to look for the known mods. Give it one or more folders that contain installed mods, such as the game's Modules folder and the Workshop folder.

Exit code `0` means the command completed. Exit code `1` means calibration failed. Exit code `2` means invalid arguments or a read error. Run `CoopCompatScan.exe` without arguments to print the usage.

## Limits

A verdict tells you what to test first. Confirm that the mod works in game with the server and a player, including a rejoin and a save reload when the feature uses saved state. The scanner can miss code generated at runtime and some calls made through reflection.

## Troubleshooting

- **Path not found.** Use **Change** and pick the game folder, the Workshop `261550` folder, or the Coop module folder for that row. The box under the results tells you which checks a missing path limits.
- **A DLL could not be read.** Check whether the mod fully extracted, the DLL named in `SubModule.xml` is present, and you can read the folder. Scan again after fixing the files. If the scanner still cannot follow the code, check the flagged method by hand.
- **Coop folder missing files.** Pick the Coop 0.1.8 module folder with **Change** next to **Bannerlord Coop**. Check the client `bin\Win64_Shipping_Client` folder for the DLLs named in the message. Restore any missing files from the Coop release, then scan again.
