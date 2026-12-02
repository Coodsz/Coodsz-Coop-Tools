using System.Text.Json;
using System.Text.Json.Serialization;

namespace CoopCompatScan;

/// <summary>
/// Command line: scan mod folders, or calibrate the scan on mods whose Coop status we already know.
/// </summary>
public static class Program
{
    private const string Usage = """
        CoopCompatScan scan <module folder>... [--coop <Modules\Coop>] [--game <Bannerlord folder>] [--out <folder>]
        CoopCompatScan calibrate <known-mods.json> --mods <folder>... [--coop <Modules\Coop>] [--game <Bannerlord folder>]
                                 [--out <folder>]

        scan       Prints one verdict line per mod and, with --out, writes <module id>.json with every signal. A folder
                   that can't be read is reported and skipped, and the exit code is then 2.
        calibrate  Scans each known mod found under the --mods folders and checks its verdict; with --out it also
                   writes calibration.json. Exit code 1 when a mod known to need work came out safer than that or
                   couldn't be read, or when no mod got a checked verdict (Pass, Over or Fail).
        --coop     Coop's module folder, so patches on methods Coop also patches are found.
        --game     The Bannerlord folder, so base types in the game DLLs can be followed.
        """;

    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Entry point; returns 0 on success, 1 on a calibration fail, 2 on bad arguments or a read error.</summary>
    public static int Main(string[] args)
    {
        try
        {
            var parsed = Arguments.Parse(args);
            return parsed.Command switch
            {
                "scan" when parsed.Positional.Count > 0 => Scan(parsed),
                "calibrate" when parsed.Positional.Count == 1 && parsed.Mods.Count > 0 => Calibrate(parsed),
                _ => Fail(Usage),
            };
        }
        catch (Exception e) when (e is ArgumentException || ModScanner.IsReadFailure(e))
        {
            return Fail(e.Message);
        }
    }

    /// <summary>Scans each folder; one that can't be read is reported and skipped, and the exit code is 2.</summary>
    private static int Scan(Arguments args)
    {
        var coop = LoadCoop(args);
        var failed = false;
        foreach (var folder in args.Positional)
        {
            ScanReport report;
            try
            {
                report = ModScanner.ScanModule(folder, coop, args.GameBins);
            }
            catch (Exception e) when (ModScanner.IsReadFailure(e))
            {
                Console.Error.WriteLine($"{folder}: {e.Message}");
                failed = true;
                continue;
            }
            Console.WriteLine($"{report.ModuleId} {report.ModuleVersion}: {report.Verdict}");
            foreach (var reason in report.Reasons.Take(5))
                Console.WriteLine($"  {reason.Kind}: {reason.Detail} ({reason.Location})");
            if (args.Out is null) continue;
            Directory.CreateDirectory(args.Out);
            File.WriteAllText(Path.Combine(args.Out, SafeName(report.ModuleId) + ".json"), JsonSerializer.Serialize(report, Json));
        }
        return failed ? 2 : 0;
    }

    private static int Calibrate(Arguments args)
    {
        var coop = LoadCoop(args);
        var rows = Calibration.Run(Calibration.Load(args.Positional[0]), args.Mods, coop, args.GameBins, Console.Error.WriteLine);
        Console.WriteLine("| Mod | Known | Scan | Result |");
        Console.WriteLine("|---|---|---|---|");
        foreach (var row in rows)
        {
            var known = row.Mod.AtLeast is { } least ? $">= {least}" : $"<= {row.Mod.AtMost}";
            Console.WriteLine($"| {row.Mod.Id} | {known} | {row.Report?.Verdict ?? "-"} | {row.Outcome} |");
        }
        int Count(CalibrationOutcome outcome) => rows.Count(r => r.Outcome == outcome);
        Console.WriteLine($"{Count(CalibrationOutcome.Pass)} pass, {Count(CalibrationOutcome.Over)} over, " +
                          $"{Count(CalibrationOutcome.Review)} review, {Count(CalibrationOutcome.Fail)} fail, " +
                          $"{Count(CalibrationOutcome.Missing)} missing, {Count(CalibrationOutcome.Error)} error");
        if (args.Out != null)
        {
            Directory.CreateDirectory(args.Out);
            File.WriteAllText(Path.Combine(args.Out, "calibration.json"), JsonSerializer.Serialize(rows, Json));
        }
        var reason = Calibration.FailureReason(rows);
        if (reason != null) Console.Error.WriteLine(reason);
        return reason is null ? 0 : 1;
    }

    /// <summary>Coop's catalogue from --coop (and the game DLLs from --game), printed once; the empty one without --coop.</summary>
    private static CoopCatalogue LoadCoop(Arguments args)
    {
        if (args.Coop is null) return CoopCatalogue.None;
        var coop = CoopCatalogue.FromModule(args.Coop, args.GameBins);
        Console.WriteLine($"Coop {coop.Version}: {coop.Count} patched methods ({coop.UnresolvedPatches} patches not readable, " +
                          $"{coop.UnreadableBodies} method bodies not readable)");
        return coop;
    }

    private static string SafeName(string id) =>
        string.Concat(id.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 2;
    }

    /// <summary>The parsed command line.</summary>
    /// <param name="GameBins">The game's own bin folder plus every module bin folder, worked out once from --game.</param>
    internal sealed record Arguments(string Command, List<string> Positional, List<string> Mods, string? Coop, List<string> GameBins,
        string? Out)
    {
        internal static Arguments Parse(string[] args)
        {
            if (args.Length == 0) return new Arguments(string.Empty, new(), new(), null, new(), null);
            var positional = new List<string>();
            var mods = new List<string>();
            string? coop = null, game = null, output = null;
            var inMods = false;
            for (var i = 1; i < args.Length; i++)
            {
                // Any option ends a --mods list.
                if (args[i].StartsWith("--", StringComparison.Ordinal)) inMods = false;
                switch (args[i])
                {
                    case "--coop": coop = TakeValue(args, ref i); break;
                    case "--game": game = TakeValue(args, ref i); break;
                    case "--out": output = TakeValue(args, ref i); break;
                    case "--mods": inMods = true; break;
                    default:
                        if (args[i].StartsWith("--", StringComparison.Ordinal)) throw new ArgumentException($"Unknown option {args[i]}");
                        (inMods ? mods : positional).Add(args[i]);
                        break;
                }
            }
            return new Arguments(args[0], positional, mods, coop, ModScanner.GameBinFolders(game), output);
        }

        /// <summary>The value after option <c>args[i]</c>, moving <paramref name="i"/> past it; another option is not a value.</summary>
        private static string TakeValue(string[] args, ref int i)
        {
            var hasValue = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal);
            if (!hasValue) throw new ArgumentException($"{args[i]} needs a value");
            i++;
            return args[i];
        }
    }
}
