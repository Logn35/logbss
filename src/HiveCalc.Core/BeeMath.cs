namespace HiveCalc.Core;

internal static class BeeMath
{
    internal static double HiveSpeed(CalcResult hive) =>
        hive.BuffStates.GetValueOrDefault("x2_convert_speed") is { Active: true } pass ? 1 + pass.Uptime : 1;

    private static double Round(double value) => Math.Floor(value + 0.5);
    private static double Rate(double amount, double time) => time > 0 ? amount / time : 0;

    internal static void Calculate(BeeResult bee, HiveSlot slot, BeeDef def, CalcResult hive, Scenario scenario, bool ratesOnly = false)
    {
        int level = Math.Clamp(slot.Level, 1, 25);
        double gifted = slot.Gifted ? 1.5 : 1;
        var stats = bee.Stats;
        var local = new Dictionary<string, StatTotal>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, list) in bee.Contributions)
        {
            var t = StatRules.Get(local, name);
            foreach (var part in list) StatRules.Add(t, part);
            stats[name] = t.Total;
        }
        double Flat(string name) => (local.GetValueOrDefault(name)?.Flat ?? 0) + (hive.Stats.GetValueOrDefault(name)?.Flat ?? 0);
        double Factor(string name)
        {
            var a = local.GetValueOrDefault(name);
            var b = hive.Stats.GetValueOrDefault(name);
            return (1 + (a?.Pct ?? 0) + (b?.Pct ?? 0)) * (a?.Mul ?? 1) * (b?.Mul ?? 1);
        }
        double Local(string name, double fallback = 1) => local.GetValueOrDefault(name)?.Total ?? fallback;
        double Crit(string name)
        {
            var extra = local.GetValueOrDefault(name);
            if (extra == null) return hive.Value(name);
            var total = hive.Stats.GetValueOrDefault(name);
            return (hive.Value(name) + (extra.Flat + extra.Pct) * (total?.Mul ?? 1)) * extra.Mul;
        }

        double growth = 0.05 * (level - 1);
        // Null energy represents a bee that never sleeps. Use a finite sentinel in the JSON output.
        stats["Energy"] = def.Energy.HasValue
            ? Round((def.Energy.Value + Flat("Bee Energy")) * (1 + growth) * Local("Bee Energy")) * hive.Value("Bee Energy") : -1;
        stats["Ability Rate"] = Factor("Bee Ability Rate");
        stats["Gather Speed"] = Factor("Bee Gather Speed");
        if (ratesOnly) return;
        double mutation = bee.Contributions.GetValueOrDefault("Gather Amount")?
            .FirstOrDefault(x => x.Active && x.SourceKind == "Mutation" && x.Op == EffectOp.Mul)?.Value ?? 1;
        double gatherFactor = Factor("Gather Amount") * gifted;
        gatherFactor *= scenario.MultiplyGatherMutation || mutation == 0 ? (1 + growth) : (mutation + growth) / mutation;
        double Gather(string color)
        {
            double basis = def.Color == color && color is "Red" or "Blue" ? Round(def.Gather * scenario.MatchingColorGather) : def.Gather;
            return Round((basis + Flat("Gather Amount")) * gatherFactor * Factor(color + " Gather Amount"));
        }
        stats["Gather"] = Gather("");
        foreach (var color in StatRules.Colors) stats[color + " Gather"] = Gather(color);
        stats["Gather Time"] = def.GatherTime;
        stats["Gather Per Second"] = Rate(stats["Gather"], def.GatherTime) * Factor("Bee Gather Speed");

        double convert = (def.Convert + Flat("Convert Amount")) * gifted * Factor("Convert Amount") *
            Factor("Convert Rate") * hive.Value(def.Color + " Bee Convert Rate") *
            hive.Value(def.Rarity + " Bee Convert Rate") * (slot.Mutation != null ? hive.Value("Mutated Bee Convert Rate") : 1) *
            (1 + 0.1 * (level - 1));
        stats["Convert Field"] = Round(convert * Factor("Field Convert Rate"));
        stats["Convert At Hive"] = Round(convert * Factor("Convert Rate At Hive"));
        stats["Convert"] = stats[scenario.AtHive ? "Convert At Hive" : "Convert Field"];
        stats["Convert Time"] = def.ConvertTime;
        stats["Field Convert Per Second"] = Rate(stats["Convert Field"], def.ConvertTime);
        stats["Shimmer"] = Local("Honey At Hive");
        stats["Balloon Convert Amount"] = Local("Balloon Convert Amount");

        string colorAttack = def.Color + " Bee Attack", rarityAttack = def.Rarity + " Bee Attack";
        string statusAttack = slot.Gifted ? "Gifted Bee Attack" : "Ungifted Bee Attack";
        stats["Attack"] = (def.Attack + Flat("Bee Attack") + Flat(colorAttack) + Flat(rarityAttack) + Flat(statusAttack)) *
            gifted * def.AttackMul * Factor("Bee Attack") * Factor(colorAttack) * Factor(rarityAttack) * Factor(statusAttack);
        stats["Attack Speed"] = Factor("Bee Attack Speed");
        stats["Speed"] = (def.Speed + Flat("Bee Movespeed")) * (1 + 0.03 * (level - 1)) * Factor("Bee Movespeed");
        stats["Bag Flight Time"] = HoneyModel.FlightSeconds(bee.SlotIndex, stats["Speed"], scenario.BagHeight);
        stats["Balloon Flight Time"] = HoneyModel.FlightSeconds(bee.SlotIndex, stats["Speed"], scenario.BalloonHeight);
        double efficiency = stats["Speed"] > 0 ? Math.Max(0, scenario.ConversionEfficiency) * HiveSpeed(hive) : 0;
        stats["Hive Convert Per Second"] = efficiency * Rate(stats["Convert At Hive"], def.ConvertTime + stats["Bag Flight Time"]);
        stats["Balloon Convert Per Second"] = efficiency * Rate(stats["Convert At Hive"] * stats["Balloon Convert Amount"],
            def.ConvertTime + stats["Balloon Flight Time"]);
        stats["Convert Per Second"] = stats[scenario.AtHive ? "Hive Convert Per Second" : "Field Convert Per Second"];
        stats["Critical Chance"] = Math.Clamp(def.CritChance + Crit("Critical Chance"), 0, 1);
        stats["Super-Crit Chance"] = Math.Clamp(def.SuperCritChance + Crit("Super-Crit Chance"), 0, 1);
        stats["Critical Power"] = Crit("Critical Power");
        stats["Super-Crit Power"] = Crit("Super-Crit Power");
        // Gifted Demon adds to its own base. An instant-conversion mutation acts on the remainder.
        double personal = def.InstantConversion, unique = 0;
        if (bee.Contributions.TryGetValue("Instant Conversion", out var conversions))
            foreach (var c in conversions.Where(c => c.Active))
            {
                if (c.SourceKind == "Mutation") unique = StatRules.Combine(unique, c.Value);
                else personal += c.Value;
            }
        stats["Instant Conversion"] = StatRules.Combine(personal, unique,
            hive.Value("Instant Conversion"), hive.Value("Unique Instant Conversion"),
            hive.Value($"Instant {def.Color} Bee Conversion"), slot.Gifted ? hive.Value("Instant Gifted Bee Conversion") : 0,
            hive.Value($"Instant {def.Rarity} Bee Conversion"), hive.Value($"Instant {def.Id} Bee Conversion"));
        stats["Gather Instant Conversion"] = StatRules.Combine(stats["Instant Conversion"],
            hive.Value("Instant Bee Gather Conversion"), hive.Value("Unique Instant Bee Gather Conversion"));
        stats["Class Pollen"] = hive.Value(slot.Gifted ? "Gifted Bee Pollen" : "Ungifted Bee Pollen") *
            hive.Value($"{def.Rarity} Bee Pollen") * hive.Value($"{def.Id} Bee Pollen") * hive.Value($"{def.Color} Bee Pollen") * Local("Pollen");
        stats["Ability Level Multiplier"] = Math.Max(1, (scenario.AbilityLevelIncludesBase ? 1 : 0) + 0.1 * level);
        foreach (var key in local.Keys)
            if (key is "Bee Ability Pollen" or "Bomb Pollen" or "Buzz Bomb Pollen" or "Red Bomb Pollen"
                or "Blue Bomb Pollen" or "Bubble Pollen") stats[key] = Factor(key);
    }

    internal static double ExpectedCrit(double chance, double power, double superChance, double superPower, bool attack = false) =>
        1 + Math.Clamp(chance, 0, 1) * (power * (1 + Math.Clamp(superChance, 0, 1) * (superPower - 1) * (attack ? 0.33 : 1)) - 1);
}
