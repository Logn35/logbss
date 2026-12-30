using System.Globalization;
using System.Text.Json;
using HiveCalc.Core;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
using var cancel = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancel.Cancel(); };
try
{
    if (args.Length == 0 || args[0] != "check-data" && args.Length < 2)
    {
        Console.Error.WriteLine("""
            HiveCalc.Cli eval <layout> [--json]
                         combos <layout>
                         combo-gains <layout> [--metric id]
                         what-matters <layout> [--metric id]
                         arrange <layout> --combos HC301,HC302 --out x.hive.json
                         optimize <layout> --out x.hive.json [--min Buoyant:14,Music:2] [--max Buoyant:18]
                             [--pin 1,2] [--bees Basic,Buoyant,...] [--combos HC388,HC486|none]
                             [--max-new 50] [--seed 1] [--threads N] [--restarts 12] [--iterations 3000] [--metric robust]
                             [--scenarios "off,week,weekend"] (geometric mean over Honeyday settings)
                             [--link-shares 0,1] (and over Token Link strengths, every combination)
                         bee-test <layout> --slot N [--metric id] (every bee type in one slot, 1 to 50)
                             [--scenarios "off,week,weekend"] [--link-shares 0,1] (as for optimize)
                         compare-honeyday <layout>
             next <layout> --target <layout> [--beequips <My beequips.json>] (single steps toward the target, best first)
                         sensitivity <layout> [--metric id] [--all]
                         compare-report <layout> <report.json> [more reports] [--adjust x.hive.json]
                             [--report-field "Field name"] (for reports without a field) [--matching-only]
                         read-report <picture.png> [more pictures] [--details]
                             (compares with the .json file beside each picture)
                         check-data
            Layout commands accept --blessing N, --beesmas on|off, --lob-share 0..1 and --gold-size N, --balloon-factor N.
            --drives R,B,W,G (0..500 each), --cloud-share 0..1, --duped-share 0..1, --map-share 0..1, --pollination N.
            --honeyday off|week|weekend, --field "Field name", --field-boost 0..4, --link-share 0..1.
            Each Token Link strength uses the pickup and pollen constants fitted for it.
            All commands accept --data <folder>.
            """);
        return 2;
    }
    string? Option(string key)
    {
        int i = Array.IndexOf(args, key);
        return i < 0 ? null : i + 1 < args.Length ? args[i + 1] : throw new ArgumentException($"Missing value for {key}.");
    }
    static string DataFolder()
    {
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
            for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "data", "bees.json"))) return Path.Combine(dir.FullName, "data");
        return "data";
    }
    var data = GameData.Load(Option("--data") ?? DataFolder());
    if (args[0] == "check-data")
    {
        var errors = DataChecks.Validate(data);
        Console.WriteLine($"Bees {data.Bees.Count}, mutations {data.Mutations.Count}, beequips {data.Beequips.Count}, combos {data.Combos.Count}, placements {data.Combos.Values.Sum(c => ComboFinder.Placements(c).Count())}");
        Console.WriteLine($"Gear {data.Gear.Count}, amulets {data.Amulets.Count}, star passives {data.StarPassives.Count}, buffs {data.Buffs.Count}, stickers {data.Stickers.Count}, fields {data.Fields.Count}");
        foreach (var problem in errors) Console.Error.WriteLine(problem);
        Console.WriteLine($"{errors.Count} problem(s).");
        return errors.Count == 0 ? 0 : 1;
    }
    if (args[0] == "read-report")
    {
        if (args.Contains("--details")) ReportPicture.Log = Console.WriteLine;
        int right = 0, wrong = 0, unread = 0;
        foreach (string path in args.Skip(1).Where(a => !a.StartsWith("--")))
        {
            using var stream = File.OpenRead(path);
            var reading = ReportPicture.Read(Picture.ReadPng(stream));
            Console.WriteLine($"{Path.GetFileName(path)}: {reading.Page}, {reading.Report.Start:yyyy-MM-dd HH:mm}");
            string known = Path.ChangeExtension(path, ".json");
            var truth = File.Exists(known) ? ReportStore.Read(known)[0] : null;
            foreach (var field in ReportField.All)
            {
                double? value = field.Get(reading.Report) * field.Scale, expected = truth == null ? null : field.Get(truth) * field.Scale;
                string verdict = "";
                if (value == null) { verdict = "NOT READ"; unread++; }
                else if (expected is double e)
                {
                    // The known values from graphs are rounded to whole percents and tenths of minutes.
                    bool same = Math.Abs(value.Value - e) <= (field.Group == "Read from graphs" ? 1.01 : field.Name == "Session hours" ? 0.0051 : 1e-9 * e);
                    verdict = same ? "" : $"WRONG, is {e}";
                    if (same) right++; else wrong++;
                }
                Console.WriteLine($"  {field.Name,-26}{value,20:#,0.###} {verdict}");
            }
            foreach (var doubt in reading.Doubts) Console.WriteLine($"  Doubtful: {doubt.Field}. {doubt.Reason}");
        }
        Console.WriteLine($"{right} as known, {wrong} different, {unread} not read.");
        return wrong == 0 ? 0 : 1;
    }
    var layout = LayoutStore.Load(args[1]);
    if (Option("--field")?.Trim() is { Length: > 0 } chosenField) layout.Scenario.Field = chosenField;
    static double NumberInRange(string text, double max = double.MaxValue)
    {
        if (!double.TryParse(text, out double value) || !double.IsFinite(value) || value < 0 || value > max)
            throw new ArgumentException($"Invalid scenario value '{text}'.");
        return value;
    }
    if (Option("--blessing") is string blessing) layout.Buffs["balloon_blessing"] = new() { Amount = NumberInRange(blessing) };
    if (Option("--lob-share") is string share) layout.Scenario.LobCollectShare = NumberInRange(share, 1);
    if (Option("--link-share") is string links) layout.Scenario.LinkShare = NumberInRange(links, 1);
    if (Option("--pollination") is string pollination) layout.Scenario.PollinationFactor = NumberInRange(pollination);
    if (Option("--cloud-share") is string cloud) layout.Scenario.CloudShare = NumberInRange(cloud, 1);
    if (Option("--duped-share") is string copies) layout.Scenario.DupedCollectShare = NumberInRange(copies, 1);
    if (Option("--map-share") is string map) layout.Scenario.MapCorruptionShare = NumberInRange(map, 1);
    if (Option("--drives") is string drives)
    {
        string[] counts = drives.Split(',', StringSplitOptions.TrimEntries);
        string[] colors = ["red", "blue", "white", "glitched"];
        if (counts.Length != colors.Length) throw new ArgumentException("Use --drives R,B,W,G.");
        for (int i = 0; i < colors.Length; i++)
        {
            if (!int.TryParse(counts[i], out int n) || n is < 0 or > HoneyModel.DriveLimit)
                throw new ArgumentException("Drive counts must be integers from 0 to 500.");
            layout.Buffs[colors[i] + "_drive_bee"] = new() { Amount = n, On = n > 0 };
        }
    }
    if (Option("--gold-size") is string size) layout.Scenario.GoldBalloonSizeFactor = NumberInRange(size);
    if (Option("--balloon-factor") is string factor) layout.Scenario.BalloonFieldBoostFactor = NumberInRange(factor);
    if (Option("--beesmas") is string seasonal)
        Beesmas.Set(layout, seasonal switch { "on" => true, "off" => false, _ => throw new ArgumentException("Use --beesmas on|off.") });
    if (Option("--honeyday") is string bonus) Honeyday.Set(layout, Honeyday.Parse(bonus));
    if (Option("--field-boost") is string stacks)
    {
        double n = NumberInRange(stacks, 4);
        layout.Buffs["field_boost"] = new() { Amount = n, On = n > 0 };
    }
    if (Beesmas.IsOn(layout)) Console.Error.WriteLine(Beesmas.Hint);
    string[]? ListOption(string key) => Option(key)?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    var honeydays = (ListOption("--scenarios") ?? []).Select(Honeyday.Parse).Distinct().ToArray();
    var linkShares = (ListOption("--link-shares") ?? []).Select(s => NumberInRange(s, 1)).Distinct().ToArray();
    string over = (honeydays.Length == 0 ? "" : " over " + string.Join(", ", honeydays)) +
        (linkShares.Length == 0 ? "" : " at Link strength " + string.Join(", ", linkShares));
    if (linkShares.Length > 0 || args[0] == "bee-test") Console.WriteLine("Token Link: " + LinkCalibration.Help);
    if (args[0] is not ("eval" or "compare-report")) Console.Error.WriteLine(Tuning.Source(layout.Scenario));
    switch (args[0])
    {
        case "next":
            foreach (var c in ComboReasons.Inactive(layout, data)) Console.WriteLine(c);
            foreach (var step in UpgradePlanner.Rank(layout, LayoutStore.Load(Option("--target") ?? throw new ArgumentException("Use --target <layout>.")),
                data, Option("--beequips") is string owned ? OwnedBeequip.Load(owned, data) : []))
                Console.WriteLine($"{step.Fraction,9:P2}{(step.Uncertain ? "?" : " ")} {step.Kind,-8}  {step.Name}{(step.RequiredBy == null ? "" : $"   [required for {step.RequiredBy}, {step.ComboFraction:P1}]")}   {step.Note}");
            break;
        case "eval":
            var r = Calculator.Calculate(layout, data);
            if (args.Contains("--json"))
            {
                Console.Error.WriteLine(Tuning.Source(layout.Scenario));
                Console.WriteLine(JsonSerializer.Serialize(r, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true, IncludeFields = true }));
            }
            else
            {
                Console.WriteLine(Tuning.Source(layout.Scenario));
                foreach (var m in r.Metrics) Console.WriteLine($"{m.Name,-40} {m.Value:G10}");
                foreach (var t in r.Stats.Values.OrderBy(t => t.Stat)) Console.WriteLine($"{t.Stat,-40} {t.Total:G10}");
                foreach (string warning in r.Warnings) Console.Error.WriteLine(warning);
            }
            break;
        case "compare-report":
        {
            var paths = args.Skip(2).TakeWhile(a => !a.StartsWith("--")).ToArray();
            var reports = (paths.Length > 0 ? paths.SelectMany(ReportStore.Read) : ReportStore.LoadBeside(args[1])).ToList();
            if (reports.Count == 0) throw new ArgumentException("Specify at least one report, or store reports beside the layout.");
            int partial = reports.RemoveAll(r => !r.UseAsHour);
            if (partial > 0) Console.WriteLine($"Skipped {partial} part session(s) or hours with a hive change.");
            if (reports.Count == 0) break;
            foreach (var report in reports.Where(r => string.IsNullOrWhiteSpace(r.Field)))
                report.Field = Option("--report-field")?.Trim() is { Length: > 0 } named ? named :
                    throw new ArgumentException($"Which field was report '{report.Id}' in? Use --report-field \"Field name\" for reports without a field.");
            string current = layout.Scenario.Field;
            int other = reports.Count(r => !ReportComparison.IsInField(r, current));
            if (other == reports.Count) throw new ArgumentException($"No reports are in {current}.");
            if (other > 0)
            {
                if (!args.Contains("--matching-only"))
                    throw new ArgumentException($"Some reports are in another field. Use --matching-only to use only {current}.");
                reports.RemoveAll(r => !ReportComparison.IsInField(r, current));
                Console.WriteLine($"Skipped {other} report(s) from other fields.");
            }
            void Print(string title)
            {
                Console.WriteLine($"{title}\nMeasure\tCalculator\tReport\tRatio");
                foreach (var row in ReportComparison.Compare(layout, data, reports))
                    Console.WriteLine($"{row.Name}\t{row.Predicted:G5}\t{row.Measured:G5}\t{(double.IsNaN(row.Ratio) ? "" : row.Ratio.ToString("F2"))}");
            }
            static string Corrections(Scenario s) =>
                $"{Tuning.Source(s)} Token pickup x{s.PickupCorrection:F3}, pollen x{s.PollenCorrection:F3}, conversion x{s.ConversionEfficiency:F3}";
            Print($"{reports.Count} report(s). {Corrections(layout.Scenario)}");
            var fit = ReportComparison.Fit(layout, data, reports, cancel.Token);
            if (fit.Hours == 0) throw new ArgumentException("These hours have no values to adjust with.");
            fit.Apply(layout.Scenario);
            Print($"\nUsed {fit.Hours} hour(s) in {current}. {Corrections(layout.Scenario)}");
            if (Option("--adjust") is string adjusted)
            {
                LayoutStore.Save(adjusted, layout);
                Console.WriteLine($"Saved {adjusted}");
            }
            break;
        }
        case "bee-test":
        {
            var metric = Option("--metric") ?? "honeyIndex";
            if (!int.TryParse(Option("--slot") ?? throw new ArgumentException("Specify --slot N."), out int slot) || slot < 1 || slot > Math.Min(layout.SlotCount, layout.Slots.Length))
                throw new ArgumentException("Choose an open slot from 1 to 50.");
            var now = layout.Slots[slot - 1];
            Console.WriteLine($"Slot {slot} now has {now.Bee} (level {now.Level}{(now.Gifted ? ", gifted" : "")}, {now.Mutation ?? "no mutation"}, {now.Beequip?.Id ?? "no beequip"}). Rows have the same level and gifted state, no beequip and their best mutation.");
            Console.WriteLine($"Change in {metric}{over}\tBee\tLinks 0\tLinks {layout.Scenario.LinkShare:G3}\tLinks 1\tMutation\tValue\tNote");
            foreach (var row in BeeTest.Run(layout, data, slot - 1, metric, cancel.Token, honeydays, linkShares).Where(r => BeeTest.Allowed(layout, data, slot - 1, r)))
                Console.WriteLine($"{row.Fraction:+0.00%;-0.00%;0.00%}\t{row.Bee}\t{row.LinksOff:+0.00%;-0.00%;0.00%}\t{row.LinksOwn:+0.00%;-0.00%;0.00%}\t{row.LinksFull:+0.00%;-0.00%;0.00%}\t{(row.Mutation == null ? "none" : $"{row.Mutation} {row.MutationValue:G4}")}\t{row.Value:G6}\t{row.Note}");
            break;
        }
        case "compare-honeyday":
        {
            Console.WriteLine("Honeyday\tHoney/h\tRobust\tFill\tConversion min\tBest gather min\tHoney/h at best gather");
            var table = Honeyday.Compare(layout, data);
            foreach (string warning in Honeyday.ComparisonWarnings(table)) Console.Error.WriteLine(warning);
            foreach (var row in table)
                Console.WriteLine($"{row.Bonus}\t{row.Honey:G5}\t{row.Robust:G5}\t{row.Fill:P0}\t{row.ConvertMinutes:F2}\t{row.BestGather:F2}\t{row.BestHoney:G5}");
            Console.WriteLine("\nBest single swaps for the weekend");
            foreach (var swap in Honeyday.BestSwaps(layout, data, HoneydayBonus.Weekend, cancellationToken: cancel.Token))
                Console.WriteLine($"{swap.Fraction:+0.00%;-0.00%}\tslot {swap.Slot + 1}\t{swap.From} to {swap.To}\t{(swap.Mutation == null ? "no mutation" : $"{swap.Mutation} {swap.MutationValue:G4}")}");
            break;
        }
        case "combo-gains":
        case "what-matters":
        {
            var metric = Option("--metric") ?? "honeyIndex";
            bool gains = args[0] == "combo-gains";
            var rows = gains ? HoneyAnalysis.ComboGains(layout, data, metric, cancel.Token)
                : HoneyAnalysis.WhatMattersMost(layout, data, metric, cancel.Token);
            Console.WriteLine($"Change in {metric}\tDelta\tGroup\tName");
            foreach (var row in rows)
                Console.WriteLine($"{row.Fraction:+0.00%;-0.00%;0%}\t{row.Delta:G8}\t{row.Group}\t{row.Name}");
            break;
        }
        case "combos":
            foreach (var m in ComboFinder.Find(layout, data, 2).OrderBy(m => m.Missing).ThenBy(m => m.Code))
            {
                string detail = m.IsActive ? "active" : m.BlockedBy != null ? $"blocked by {m.BlockedBy}" :
                    string.Join(", ", m.Requirements.Select(req => $"slot {req.SlotIndex + 1} needs {req.Reason}"));
                Console.WriteLine($"{m.Code} {m.Name} [{string.Join(",", m.SlotIndexes.Select(i => i + 1))}] {detail}");
            }
            break;
        case "arrange":
            string path = Option("--out") ?? throw new ArgumentException("Specify --out <file>.");
            string[] codes = (Option("--combos") ?? throw new ArgumentException("Specify --combos <list>.")).Split(',', StringSplitOptions.TrimEntries);
            var best = ComboArranger.Arrange(layout, data, codes, cancellationToken: cancel.Token);
            LayoutStore.Save(path, best.Layout);
            foreach (var code in codes)
                Console.WriteLine($"{code} {(best.Combos.Any(m => m.Code.Equals(code, StringComparison.OrdinalIgnoreCase)) ? "active" : "not found")}");
            break;
        case "optimize":
        {
            string output = Option("--out") ?? throw new ArgumentException("Specify --out <file>.");
            int Number(string key, int fallback) => Option(key) is string value ? int.Parse(value) : fallback;
            var options = new OptimizerOptions
            {
                Seed = Number("--seed", 1), Iterations = Number("--iterations", 3000),
                Restarts = Number("--restarts", 12), Threads = Number("--threads", Environment.ProcessorCount),
                MaxNewBees = Number("--max-new", 50), Metric = Option("--metric") ?? "robust",
                Pinned = (ListOption("--pin") ?? []).Select(n => int.Parse(n) - 1).ToHashSet(),
                AllowedBees = ListOption("--bees")?.ToHashSet(),
                Scenarios = honeydays, LinkShares = linkShares,
                AllowedCombos = Option("--combos") == "none" ? [] : ListOption("--combos")?.ToHashSet()
            };
            void Bounds(string key, Dictionary<string, int> bounds)
            {
                foreach (var pair in ListOption(key) ?? [])
                {
                    var parts = pair.Split(':', 2);
                    if (parts.Length != 2 || !data.Bees.TryGetValue(parts[0], out var bee))
                        throw new ArgumentException($"Expected {key} Bee:count.");
                    bounds[bee.Id] = int.Parse(parts[1]);
                }
            }
            Bounds("--min", options.Minimum);
            Bounds("--max", options.Maximum);
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var win = HiveOptimizer.Optimize(layout, data, options, cancel.Token, new ConsoleProgress());
            LayoutStore.Save(output, win.Layout);
            double gain = win.StartScore == 0 ? 0 : win.Score / win.StartScore - 1;
            Console.WriteLine($"{options.Metric}{over} {win.StartScore:G9} -> {win.Score:G9} ({gain:+0.00%;-0.00%;0%}), {win.NewBees} new bees");
            Console.WriteLine(string.Join(", ", win.Result.Bees.CountBy(b => b.Bee).OrderByDescending(x => x.Value)
                .Select(x => $"{x.Value} {x.Key}")));
            foreach (var combo in win.Result.Combos)
            {
                var mutation = data.Combos[combo.Code].Mutation;
                var cost = mutation == null ? "" : " requires " + mutation + " on slots " +
                    string.Join(", ", combo.SlotIndexes.Select(i => $"{i + 1} ({win.Layout.Slots[i].MutationValue:G5})"));
                Console.WriteLine($"{combo.Code} {combo.Name}{cost}");
            }
            foreach (var m in win.Result.Metrics.Where(m => m.Id is "honeyIndex" or "robust" or "fill" or "capacity" or "bestGatherMinutes" or "honeyLow" or "honeyHigh" or "fullMinutes" or "tripMinutes" or "balloonsPerSecond" or "fieldHourly" or "homeHourly"))
                Console.WriteLine($"{m.Name,-32} {m.Value:G9}");
            foreach (var warning in win.Result.Warnings) Console.Error.WriteLine(warning);
            Console.WriteLine($"Saved {output} in {timer.Elapsed.TotalSeconds:F2}s");
            break;
        }
        case "sensitivity":
            Console.WriteLine("Change\tSource or stat\tHoney index delta\tMetric delta");
            foreach (var row in Sensitivity.Analyze(layout, data, Option("--metric") ?? "honeyIndex", cancel.Token, args.Contains("--all")).OrderByDescending(row => row.MetricDelta))
                Console.WriteLine($"{row.Change}\t{row.Name}\t{row.HoneyDelta:G8}\t{row.MetricDelta:G8}");
            break;
        default: throw new ArgumentException($"Unknown command '{args[0]}'.");
    }
    return 0;
}
catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or ArgumentException or FormatException or OverflowException or UnauthorizedAccessException or OperationCanceledException)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

sealed class ConsoleProgress : IProgress<OptimizerProgress>
{
    private int last;
    public void Report(OptimizerProgress progress)
    {
        int step = (int)(progress.Fraction * 10);
        if (step <= last) return;
        last = step;
        Console.Error.WriteLine($"Search {progress.Fraction:P0}, best {progress.BestScore:G7}");
    }
}
