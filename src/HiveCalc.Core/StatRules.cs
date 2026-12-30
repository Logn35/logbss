namespace HiveCalc.Core;

internal static class StatRules
{
    internal static readonly string[] Colors = ["Blue", "Red", "White"];

    /// <summary>Decides effects that hold "in blue fields". A new field says it itself, with "colour" in fields.json.</summary>
    internal static string FieldColor(string field, GameData data) => data.Fields.GetValueOrDefault(field)?.Colour ?? field.ToLowerInvariant() switch
    {
        "pine tree forest" or "bamboo field" or "stump field" or "blue flower field" or "blue" or "blue field" => "Blue",
        "mushroom field" or "strawberry field" or "rose field" or "pepper patch" or "red" or "red field" => "Red",
        _ => "White"
    };

    internal static bool Conversion(string name) => name.EndsWith("Conversion", StringComparison.OrdinalIgnoreCase)
        && (name.Contains("Instant", StringComparison.OrdinalIgnoreCase) && !name.StartsWith("Honey") || name == "Goo Conversion");

    internal static bool Chance(string name) => Conversion(name) || name.EndsWith(" Chance") ||
        name is "Defense" or "Monster Respawn Time";

    internal static double Base(string name) => name switch
    {
        "Critical Power" or "Super-Crit Power" => 2,
        "Player Movespeed" => 20,
        "Jump Power" => 55,
        "Capacity" or "Gather Amount" or "Convert Amount" or "Movement Collection" or "Conversion Links" or "Cogs Per Round" or "Quest Reroll"
            or "Lob Bounce" or "Lob Field Boundary Bounce" => 0,
        _ when name.EndsWith("Bee Attack") || name.StartsWith("Max ") || Chance(name) => 0,
        _ => 1
    };

    internal static string Group(string name) => name switch
    {
        _ when name.Contains("Capacity") => "Capacity",
        _ when name.Contains("Honey") => "Honey",
        _ when name.Contains("Convert") || name.Contains("Conversion") => "Conversion",
        _ when name.Contains("Crit") => "Critical",
        _ when name.Contains("Attack") || name.Contains("Damage") || name == "Defense" => "Attack",
        _ when name.Contains("Move") || name == "Jump Power" => "Movement",
        _ when name.Contains("Nectar") => "Nectar",
        _ when name.Contains("Field") || name.Contains("Patch") || name.Contains("Forest") => "Field",
        _ when name.Contains("Pollen") || name.Contains("Goo") => "Pollen",
        _ when name.Contains("Token") || name.Contains("Ability") || name.Contains("Duration") || name.Contains("Stacks") => "Tokens",
        _ => "Other"
    };

    internal static StatTotal Get(Dictionary<string, StatTotal> stats, string name)
    {
        if (!stats.TryGetValue(name, out var t))
        {
            double basis = Base(name);
            t = new StatTotal { Stat = name, Base = basis, Total = basis, Group = Group(name),
                Format = Chance(name) ? "percent" : basis is 1 or 2 ? "multiplier" : "number" };
            stats.Add(name, t);
        }
        return t;
    }

    internal static void Add(StatTotal t, Contribution c)
    {
        t.Contributions.Add(c);
        if (!c.Active) return;
        switch (c.Op)
        {
            case EffectOp.Add: t.Flat += c.Value; break;
            case EffectOp.Pct: t.Pct += c.Value; break;
            case EffectOp.Mul: t.Mul *= c.Value; break;
        }
        if (c.Op == EffectOp.Mul && c.SourceKind == "Gifted")
        {
            var parts = t.Contributions;
            double factor = 1;
            t.Mul = 1;
            foreach (var part in parts.Where(p => p.Active && p.Op == EffectOp.Mul))
                if (part.SourceKind == "Gifted") factor += part.Value - 1;
                else t.Mul *= part.Value;
            t.Mul *= factor;
            for (int i = 0; i < parts.Count; i++)
                if (parts[i] is { Active: true, Op: EffectOp.Mul, SourceKind: "Gifted" })
                    parts[i] = parts[i] with { Note = $"Gifted bonuses add up to x{factor:G5}" };
        }
        t.Total = Chance(t.Stat) || t.Stat is "Critical Power" or "Super-Crit Power"
            ? (t.Base + t.Flat + t.Pct) * t.Mul : (t.Base + t.Flat) * (1 + t.Pct) * t.Mul;
        if (Conversion(t.Stat)) t.Total = Math.Clamp(t.Total, 0, 1);
        if (Conversion(t.Stat) && t.Stat.StartsWith("Unique"))
        {
            double remaining = 1;
            foreach (var part in t.Contributions)
                if (part.Active && part.Op != EffectOp.Mul) remaining *= 1 - part.Value;
            t.Total = Math.Clamp((1 - remaining) * t.Mul, 0, 1);
        }
    }

    internal static double Value(this CalcResult result, string name) =>
        result.Stats.GetValueOrDefault(name)?.Total ?? Base(name);

    internal static double Combine(params ReadOnlySpan<double> fractions)
    {
        double remaining = 1;
        foreach (var f in fractions) remaining *= 1 - Math.Clamp(f, 0, 1);
        return 1 - remaining;
    }
}
