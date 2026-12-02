# CoopCompatScan

Reads a Bannerlord mod's DLLs (it never runs them) and sorts the mod into a Coop compatibility category, so we know
which mods need nothing, which need settings sync, and which need an adapter, before anyone spends days on them.
It is the first step of making many mods work with Coop: sort them cheaply, then spend real work only where it's needed.

A window over the same scan, for ticking installed mods and reading the verdicts, is in
[tools\CoopCompatScanner](../CoopCompatScanner/README.md).

## Run it

```
dotnet run --project tools\CoopCompatScan -c Release -- scan "<Steam>\steamapps\workshop\content\261550\<item>" ^
    --coop "<Bannerlord>\Modules\Coop" --game "<Bannerlord>" --out artifacts\compat-scan
```

- `scan` takes one or more module folders (the folder with `SubModule.xml`). It reads the DLLs in both
  `bin\Win64_Shipping_Client` and `bin\Win64_Shipping_Server`, so server only modules are covered, and a DLL named in
  `SubModule.xml` that is in neither folder needs a manual review (see Unresolved below). It prints one verdict line
  per mod with its top reasons, and with `--out` writes `<module id>.json` with every signal, the file hashes and the
  Coop version. A folder whose `SubModule.xml` is broken or locked is reported and skipped, the rest are still
  scanned, and the exit code is then 2. A DLL that can't be read (locked, damaged or obfuscated, even when another
  DLL calls into it, or when it is a game or library DLL the mod uses) is a manual review signal for its mod instead,
  and so is a type whose lookup exceeds its depth limit. A damaged Coop DLL stops `--coop` with an error
  naming it.
- `--coop` reads Coop's own Harmony patches and type names from every Coop DLL (GameInterface, Common, Coop.*,
  Missions.*, not the libraries shipped beside them), so a mod patch on a method Coop also patches is found, and a
  patch on Coop's own code is matched against Coop's real types.
  Without it the overlap check is skipped, and a patch counts as "patches Coop itself" only for types in the
  `GameInterface` and `Coop` namespaces.
- The scan looks for game and library DLLs only in the mod's own bin folders and the `--game` folders (never the
  folder it runs from), so a verdict doesn't depend on where it runs. A `[HarmonyPatch]` attribute that names a
  `MethodType` needs Harmony's own DLL to read; without it that target is Unresolved.
- `--game` lets the scan follow base types into the game's DLLs, find the base type that really declares a method a
  patch looks up through a subclass, and check the body of a game call whose name looks like a read. Without it,
  lookups that search base types (AccessTools.Method, Type.GetMethod) stay Unresolved and read names are trusted.
- `calibrate known-mods.json --mods <folder>... [--out <folder>]` scans every mod in the list it finds under the
  folders and grades it: Pass, Over (a known working mod landed higher), Review (a known working mod was in range but
  had code the scan couldn't follow), Fail, Missing or Error (its files could not be read). With `--out` it also
  writes `calibration.json`. Exit code 1 means a mod known to need work came out safer than that or couldn't be read
  (its bound went unchecked), or no mod got a checked verdict (Pass, Over or Fail) at all.

## Categories

| Verdict | Means | Typical signals |
|---|---|---|
| WorksAsIs | Install on the server and every player | View models, UI patches, items or troops from XML, no code |
| SettingsSyncOnly | Works when every PC uses the host's MCM settings | MCM settings classes |
| ThinAdapter | The logic is fine but runs in the wrong place | Saved behaviour data, campaign or battle writes (anything without a read name), writes reached from a button, dialog, popup or hotkey, `Hero.MainHero` in server side logic, direct field writes, model caches, config files, patches on campaign or battle methods, a patch on a method Coop patches that can't skip it (postfix, finalizer, void prefix, transpiler), a patch on Coop's own code |
| RealWork | Needs new sync | New settlements, heroes, clans, parties, items or troops at runtime, custom party components or kingdom decisions, agent writes, own threads, native code, a prefix that can skip a method Coop patches (one that returns bool, or one the scan can't see) |
| Blocked | Clashes with how Coop works | A patch that can replace the save system: a prefix that returns bool or whose method can't be read, a transpiler, or a patch whose kind can't be read |
| Unresolved | The scan could not follow some code in a mod it would otherwise call WorksAsIs or SettingsSyncOnly (a higher category is shown as is, with the manual review flag set) | Reflection writes, code built at runtime (DynamicMethod, IL generators, compiled expressions), patch targets or patch methods it can't read (including a HarmonyMethod whose method field is rewritten), PatchProcessor patches, MonoMod detours, a declared DLL that is missing or can't be read, a method body Cecil can't decode |

A mod lands in the highest category any signal points to. When signals disagree it picks the higher one, because a
wrong "works as is" costs a player a save while a wrong "needs an adapter" only costs us a look. Every verdict lists
the methods behind it, and a write reached from a UI callback lists the chain of mod methods from the callback to it.

How the tracing works: every method of a view model or screen, every patch on a UI method, every delegate handed to
a dialog line, game menu or popup, and every method that reads a hotkey is a UI root. The scan follows calls,
delegates and virtual overrides through the mod's own code from those roots, and any game state write it reaches is a
client initiated write. BUTR's shared helper sources compiled into many mods are read as outside calls, like the
Harmony they wrap.

## Calibration

Run only on mods whose Coop status we already know (`known-mods.json`, each entry names its source). On 2026-11-29
with Bannerlord 1.5.7 and Coop v0.1.8 (2002 methods Coop patches; 178 Coop patches, mostly field transpilers that
find their targets in a TargetMethods list, aren't readable from constants):

| Result | Mods |
|---|---|
| Known to need work, scan agrees (10) | Diplomacy, Improved Garrisons, RBM, My Little Warband, Settlement Culture Drift, Agriculture Estate, Xorberax Legacy, More Nations Remastered, Retinues, TAOM |
| Known to work, scan agrees (8) | CC's Banners, Better Time (at most ThinAdapter), 6 item mods |
| Known to work, scan says higher (1) | Dismemberment Plus: reads a JSON config file, which needs a small reader per mod to sync |
| Known to need work, scan says safer | none |

Most "works" entries were tested on older Coop versions (0.1.5 or 0.1.6), so they check the scan's direction more than
today's exact status. The list has few known working code mods, so the low side is the weaker check.

## Known limits

- Static reading only: code built at runtime, reflection by name, patch targets in variables or fields,
  TargetMethods lists and enumerator or async targets are flagged Unresolved, never followed. The IL value tracker
  reads a method in order and does not follow branches: it trusts a local only when it is stored once, in the
  method's first block, and never passed by reference, so anything else is Unresolved.
- Game entry points are every override of a game method and every Harmony patch method (even one mod code also
  calls, like a tick primed at start up), and every method no mod code calls. A delegate to a game method (a method
  group) counts as a call to it. A `base.X()` call from an override `X` runs the game's own default for that
  hook and isn't counted as a write.
- A Hero.MainHero read is left out only when UI roots reach it and no other entry point does. A method that builds
  a dialog line reaches the callback through its delegate, so a read inside a dialog callback is kept (the scan can't
  tell a dialog delegate from an event listener made in the same method).
- Registering a start up definition (skill effects, perks, traits) only stays harmless when the registering code is
  reached from a module's start up methods (OnSubModuleLoad, OnGameStart and the like) and from nothing else; from a
  tick, an event or a button it counts as a runtime object.
- A reflection lookup that searches base types (AccessTools.Method, PropertyGetter, Type.GetMethod) is only read when
  one member of that name exists in the whole type chain, because overloads are picked by parameter types the scan
  doesn't follow. A constructor lookup is read only without parameter types.
- A hook named in a `HarmonyMethod` is looked up in the patching code's own DLL, then in its own bin folder, so a
  client and a server build of one mod (and a hooks DLL each build ships) are read as the builds they are. A name that
  still matches more than one method is an unknown hook. The match is by type and method name, not assembly: if a
  hook's real DLL isn't scanned and another scanned DLL has a method with the same full name, that one is taken.
- Every `MBRandom` member counts as a game write, getters such as `RandomFloat` included, because most of them
  advance the campaign's saved random generator; only the `Nondeterministic` ones, which use a private generator, are
  left out. Helpers that take an explicit seed are flagged too, to be safe. The same goes for `Extensions.Shuffle`
  and any `Extensions` member with Random in its name (`GetRandomElement` and its variants).
- Coop overlap is matched by type and method name, not by overload, so a mod patching another overload of a method
  Coop patches is still flagged (the safe direction).
- Any call on a game state or battle type (campaign, TaleWorlds.Core such as `Game`, object manager, agents and the
  mission, apart from stateless helpers like `GameTexts`) that isn't clearly a read (Get, Is, Find, Calculate and the
  like, with no write word such as Create or Set in the name) counts as a possible write, and so does a direct write to
  one of their fields, because game writes such as `Hero.Heal`, `MBObjectManager.UnregisterObject` or
  `Agent.SetMaximumSpeedLimit` don't follow one naming pattern. With `--game`, a read named call still counts when
  its own game body writes a field or makes a game state or battle call without a read name (a `GetPosition` that
  also moves the party). That body check is one level deep, and a game body that is there but can't be decoded
  makes the call Unresolved.
- XML data (new kingdoms, clans, settlements in ModuleData) is not read yet.
- It says what kind of work a mod needs, not that it works: every verdict still gets a smoke test on two PCs (use the
  feature, rejoin, save and reload).
