namespace HiveCalc.Core;

public enum HoneydayBonus { Off, Week, Weekend }

/// <summary>The server-wide Honeyday bonus of 2026. The weekend replaces the week.</summary>
public static class Honeyday
{
    private const string WeekId = "honeyday_week", WeekendId = "honeyday";
    public static readonly string[] Names = ["Off", "Week ×1.25", "Weekend ×2"];

    public static HoneydayBonus Get(HiveLayout layout)
    {
        bool On(string id) => layout.Buffs.GetValueOrDefault(id) is { On: true, Amount: > 0 };
        return On(WeekendId) ? HoneydayBonus.Weekend : On(WeekId) ? HoneydayBonus.Week : HoneydayBonus.Off;
    }

    // A hand-edited layout may enable both mutually exclusive buffs. Without precedence
    // each would suppress the other. Replace the local entry, never edit a shared choice.
    internal static void ResolveOverlap(Dictionary<string, BuffChoice> choices)
    {
        if (choices.GetValueOrDefault(WeekId) is { On: true, Amount: > 0 } &&
            choices.GetValueOrDefault(WeekendId) is { On: true, Amount: > 0 })
            choices[WeekId] = new() { On = false };
    }

    public static void Set(HiveLayout layout, HoneydayBonus bonus)
    {
        foreach (var (id, on) in new[] { (WeekId, bonus == HoneydayBonus.Week), (WeekendId, bonus == HoneydayBonus.Weekend) })
            if (on) layout.Buffs[id] = new();
            else if (layout.Buffs.TryGetValue(id, out var buff)) buff.On = false;
    }

    public static HoneydayBonus CustomBonus(HiveLayout layout)
    {
        var effects = layout.Custom.Where(x => x.On && x.Source.Contains("Honeyday", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (effects.Length != 2 || effects.Any(x => x.Op != EffectOp.Mul) ||
            !effects.Select(e => e.Stat).Order().SequenceEqual(["Convert Rate", "Pollen"]) ||
            effects[0].Value != effects[1].Value) return HoneydayBonus.Off;
        return effects[0].Value switch { 1.25 => HoneydayBonus.Week, 2 => HoneydayBonus.Weekend, _ => HoneydayBonus.Off };
    }

    public static void ConvertCustom(HiveLayout layout)
    {
        var bonus = CustomBonus(layout);
        if (bonus == HoneydayBonus.Off) return;
        layout.Custom.RemoveAll(x => x.On && x.Source.Contains("Honeyday", StringComparison.OrdinalIgnoreCase));
        Set(layout, bonus);
    }

    public static HoneydayBonus Parse(string text) => text.Trim().ToLowerInvariant() switch
    {
        "off" => HoneydayBonus.Off, "week" => HoneydayBonus.Week, "weekend" => HoneydayBonus.Weekend,
        _ => throw new ArgumentException($"Unknown Honeyday '{text}'. Use off, week or weekend.")
    };

    /// <summary>A hand-made effect named Honeyday would count the bonus twice.</summary>
    internal static bool EnteredTwice(HiveLayout layout) => Get(layout) != HoneydayBonus.Off &&
        layout.Custom.Any(c => c.On && c.Source.Contains("Honeyday", StringComparison.OrdinalIgnoreCase));

    public static List<HoneydayRow> Compare(HiveLayout layout, GameData data)
    {
        var work = LayoutStore.Clone(layout);
        return Enum.GetValues<HoneydayBonus>().Select(bonus =>
        {
            Set(work, bonus);
            var result = Calculator.Calculate(work, data);
            double Metric(string id) => HoneyAnalysis.Value(result, id);
            return new HoneydayRow(bonus, Metric("honeyIndex"), Metric("robust"), Metric("fill"), Metric("convertMinutes"),
                Metric("bestGatherMinutes"), Metric("bestHoneyPerHour"))
            {
                UnknownBalloonGrowth = result.Warnings.Contains(HoneyModel.FieldBoostWarning),
                DuplicateBonus = EnteredTwice(work)
            };
        }).ToList();
    }

    public static IEnumerable<string> ComparisonWarnings(IReadOnlyList<HoneydayRow> rows)
    {
        if (rows.Any(r => r.UnknownBalloonGrowth)) yield return HoneyModel.FieldBoostWarning;
        if (rows.Any(r => r.DuplicateBonus))
            yield return "Custom Honeyday effects remain active in Off and count twice in Week and Weekend.";
    }

    /// <summary>Best single bee changes under one bonus. Each pair of old and new bee appears once, in its best slot.
    /// The beequip stays if the new bee may wear it. The most promising swaps get their best mutation.</summary>
    public static List<HoneydaySwap> BestSwaps(HiveLayout layout, GameData data, HoneydayBonus bonus, int count = 3,
        CancellationToken cancellationToken = default)
    {
        const string metric = "honeyIndex";
        var start = LayoutStore.Clone(layout);
        Set(start, bonus);
        double before = HoneyAnalysis.Value(Calculator.Calculate(start, data), metric);
        if (before <= 0) return [];
        int[] slots = Enumerable.Range(0, ComboFinder.Open(start)).Where(i => start.Slots[i].Bee != null).ToArray();
        var present = slots.Select(i => start.Slots[i].Bee).ToHashSet();
        var options = new ParallelOptions { CancellationToken = cancellationToken };
        var first = new List<(int Slot, BeeDef Bee, double Value)>[slots.Length];
        Parallel.For(0, slots.Length, options, n =>
        {
            int slot = slots[n];
            // The calculator reads the layout without mutating it. Reuse one private copy per slot.
            var work = LayoutStore.Clone(start);
            var trial = work.Slots[slot];
            var item = trial.Beequip;
            first[n] = [];
            foreach (var bee in data.Bees.Values)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (bee.Id == start.Slots[slot].Bee || (bee.EventUnique || bee.Rarity == "Event") && present.Contains(bee.Id)) continue;
                trial.Bee = bee.Id;
                trial.Beequip = item != null && data.Beequips.GetValueOrDefault(item.Id)?.Requires.Unmet(bee, trial, data).Any() == false
                    ? item : null;
                first[n].Add((slot, bee, HoneyAnalysis.Value(Calculator.Calculate(work, data), metric)));
            }
        });
        var candidates = first.SelectMany(x => x).GroupBy(x => (start.Slots[x.Slot].Bee, x.Bee.Id))
            .SelectMany(g => g.OrderByDescending(x => x.Value).Take(2)).OrderByDescending(x => x.Value).Take(40).ToArray();
        var second = new HoneydaySwap[candidates.Length];
        Parallel.For(0, candidates.Length, options, i =>
        {
            var (slot, bee, _) = candidates[i];
            var trial = LayoutStore.Clone(start);
            trial.Slots[slot].Bee = bee.Id;
            var (mutation, value, _, score) = BeeTest.BestMutation([trial], data, slot, metric);
            second[i] = new(slot, start.Slots[slot].Bee!, bee.Id, mutation, value, score / before - 1);
        });
        return second.OrderByDescending(s => s.Fraction).DistinctBy(s => (s.From, s.To)).Where(s => s.Fraction > 0).Take(count).ToList();
    }
}

public sealed record HoneydayRow(HoneydayBonus Bonus, double Honey, double Robust, double Fill, double ConvertMinutes, double BestGather, double BestHoney)
{
    public bool UnknownBalloonGrowth { get; init; }
    public bool DuplicateBonus { get; init; }
}
public sealed record HoneydaySwap(int Slot, string From, string To, string? Mutation, double MutationValue, double Fraction);
