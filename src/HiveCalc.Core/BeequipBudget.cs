namespace HiveCalc.Core;

public sealed record BeequipBudget(int Points, double MinimumStars, List<string> Problems)
{
    public const int PointLimit = 20;
    public int MinimumWaxes => (Points + 3) / 4;
    public bool Valid => Points <= PointLimit && Problems.Count == 0;

    // Potential changes the odds, not the endpoints. Any positive chance is enough for a possible roll.
    public static BeequipBudget Calculate(BeequipChoice choice, BeequipDef def)
    {
        int points = 0;
        double stars = 0;
        List<string> problems = [];
        foreach (var (key, value) in choice.Values)
        {
            var s = def.Stats.FirstOrDefault(row => row.Key == key);
            if (s == null) { problems.Add($"Unknown stat {key}"); continue; }
            double neutral = s.Op == EffectOp.Mul ? 1 : 0;
            // The tables say upgrades give nothing here, but real items show more (Candy Ring 25% + 24%).
            // Their wax costs are unknown, so accept what the player sees within reason.
            if (s.Bugged != null && s.MaxTotal is double most && value > most && value <= 2 * most) continue;
            double low = s.BaseMin ?? neutral, high = s.BaseMax ?? low;
            double step = s.UpgradeStep ?? 0, maxStep = s.UpgradeStepMax ?? step;
            int n = 0;
            for (; n <= (s.Bugged == null ? s.MaxUpgrades ?? 0 : 0); n++)
            {
                double a = low + Math.Min(step, maxStep) * n, b = high + Math.Max(step, maxStep) * n;
                if (value >= a - 1e-8 && value <= b + 1e-8) break;
            }
            if (n > (s.Bugged == null ? s.MaxUpgrades ?? 0 : 0) ||
                s.MaxTotal is double cap && (step < 0 ? value < cap - 1e-8 : value > cap + 1e-8))
            {
                string shown = s.Op == EffectOp.Pct ? $"{100 * value:0.##}%" : $"{value:G5}";
                problems.Add($"{s.Stat} {shown} is outside the recorded range. Check the beequip");
                continue;
            }
            if ((s.BaseChance == 0 && s.BaseChanceMax > 0 && s.BaseMin != null) ||
                (n > 0 && s.UpgradeWeight == 0 && s.UpgradeWeightMax > 0)) stars = 0.5;
            points += n;
        }
        if (points > PointLimit) problems.Add($"Needs at least {points} upgrade points (limit {PointLimit})");
        return new(points, stars, problems);
    }

    public static BeequipChoice Low(BeequipDef def) => Preset(def, 0, []);
    public static BeequipChoice Average(BeequipDef def) => Preset(def, 0.5, []);
    public static BeequipChoice TheoreticalMaximum(BeequipDef def, IEnumerable<string>? priority = null) =>
        Preset(def, 1, priority?.ToList() ?? []);
    public static BeequipChoice Best(BeequipDef def, IEnumerable<string>? priority = null) => TheoreticalMaximum(def, priority);

    // Audited hive stats for the blue templates. For other items budget five hard waxes.
    public static BeequipChoice GoodRoll(BeequipDef def) => def.GoodRoll is { } values
        ? new BeequipChoice { Id = def.Id, Values = values.Where(v => !def.Stats.Any(s => s.Key == v.Key && s.RareToken)).ToDictionary() }
        : Preset(def, 0.8, [], hardWax: true);

    public static BeequipChoice Preset(BeequipDef def, string name = "Good roll") => name switch
    {
        "Low" => Low(def), "Average" => Average(def), "Good roll" => GoodRoll(def),
        "Theoretical maximum" => TheoreticalMaximum(def),
        _ => throw new ArgumentException($"Unknown beequip preset '{name}'.")
    };

    private static BeequipChoice Preset(BeequipDef def, double quality, List<string> priority, bool hardWax = false)
    {
        var choice = new BeequipChoice { Id = def.Id };
        int remaining = hardWax ? 10 : (int)(PointLimit * quality);
        int Rank(BeequipStat s)
        {
            int rank = priority.FindIndex(k => k == s.Key || k == s.Stat);
            return rank < 0 ? int.MaxValue : rank;
        }
        foreach (var s in def.Stats.OrderBy(Rank))
        {
            if (s.RareToken) continue;
            double chance = s.BaseChance ?? 1;
            double q = chance + ((s.BaseChanceMax ?? chance) - chance) * quality;
            bool hasBase = s.BaseMin.HasValue && q > 0 && q >= 1 - quality;
            double low = s.BaseMin ?? (s.Op == EffectOp.Mul ? 1 : 0);
            double value = hasBase ? low + ((s.BaseMax ?? low) - low) * quality : s.Op == EffectOp.Mul ? 1 : 0;
            int upgrades = s.Bugged != null || s.BaseMin != null && !hasBase ? 0 :
                Math.Min(remaining, (int)Math.Ceiling((s.MaxUpgrades ?? 0) * quality));
            double step = s.UpgradeStepMax ?? s.UpgradeStep ?? 0;
            if (step == 0 || hardWax && s.CausticOnly) upgrades = 0;
            if (!hasBase && upgrades == 0) continue;
            value += step * upgrades;
            if (s.MaxTotal is double cap) value = step < 0 ? Math.Max(cap, value) : Math.Min(cap, value);
            choice.Values[s.Key] = Math.Round(value, 8);
            remaining -= upgrades;
        }
        return choice;
    }
}
