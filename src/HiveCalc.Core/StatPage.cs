using System.Globalization;

namespace HiveCalc.Core;

/// <summary>One line of the stat page of the game. Stats are the names of the calculator behind it, none when it does not know the stat.</summary>
public sealed record PageLine(string Group, string Name, string[] Stats)
{
    public string Key => $"game:{Group}/{Name}";
}

/// <summary>The stats as the game lists them, so a player can compare line by line.</summary>
public static class StatPage
{
    public static readonly PageLine[] Lines = [.. Build()];
    private static IEnumerable<PageLine> Build()
    {
        // "Name" or "Name=stat of the calculator" or "Name=" for a stat that is not known.
        (string Group, string[] Lines)[] page =
        [
            ("Conversion", ["Convert Rate", "Convert Rate At Hive", "Bonus Convert Amount=Convert Amount"]),
            ("Criticals", ["Critical Chance", "Critical Power", "Super-Crit Chance", "Super-Crit Power"]),
            ("Abilities", ["Bee Ability Rate", "Ability Token Lifespan", "Ability Dupe Chance=Ability Duplication Chance"]),
            ("Pollen By Color", ["Pollen", "White Pollen", "Red Pollen", "Blue Pollen"]),
            ("Pollen By Source", ["Tool Pollen", "Bee Gather Pollen", "Bee Ability Pollen", "Bomb Pollen", "Buzz Bomb Pollen", "Red Bomb Pollen", "Blue Bomb Pollen", "Bubble Pollen", "Flame Pollen", "Lob Pollen"]),
            ("Instant Conversion", ["Instant Conversion", "Instant White Conv=Instant White Conversion", "Instant Red Conv=Instant Red Conversion", "Instant Blue Conv=Instant Blue Conversion",
                "Instant Bomb Conv=Instant Bomb Conversion", "Instant Flame Conv=Instant Flame Conversion", "Unique Instant Conv=Unique Instant Conversion", "Effective Instant Conv=Instant Conversion+Unique Instant Conversion"]),
            ("Honey", ["Honey Per Pollen", "Honey At Hive", "Honey From Tokens"]),
            ("Player", ["Movespeed=Player Movespeed", "Jump Power", "Defense", "Loot Luck"]),
            ("Bees", ["Bee Movespeed", "Bond From Treats", "Bond From Battle"]),
            ("Attack", ["Bee Attack", "Red Attack=Red Bee Attack", "Blue Attack=Blue Bee Attack", "Colorless Attack=Colorless Bee Attack", "Attack Multiplier=Bee Attack", "Bee Attack Speed"]),
            ("Goo", ["Goo", "Goo Conversion", "Honey Per Goo"]),
            ("Capacity", ["Base Capacity=Capacity", "Capacity Multiplier=Capacity", "White Field Capacity", "Red Field Capacity", "Blue Field Capacity"]),
            ("Hive Totals", ["Convert Total=", "Gather Total=", "Attack Total="])
        ];
        foreach (var (group, lines) in page)
            foreach (string line in lines)
                yield return line.Split('=') is [var name, var stats] ? new(group, name, stats.Split('+', StringSplitOptions.RemoveEmptyEntries)) : new(group, line, [line]);
    }

    /// <summary>What the game shows at the hive: buffs that tokens give in the field are gone. Everything else stays as the player set it.</summary>
    public static HiveLayout WithoutTokens(HiveLayout layout, GameData data)
    {
        var hive = LayoutStore.Clone(layout);
        // Said for every one of them, since some come from a bee without a choice of the player.
        foreach (var buff in data.Buffs.Values.Where(FromTokens)) hive.Buffs[buff.Id] = new() { On = false, Amount = 0 };
        return hive;
    }

    /// <summary>Gone within minutes after leaving the field. Balloon Blessing, Tide Blessing, Bubble Bloat, Tabby Love and star passives stay.</summary>
    internal static bool FromTokens(BuffDef buff) => buff.Category == "Token buffs" &&
        (buff.DurationSec is <= 180 || buff.Id is "festive_mark" or "balloon_aura" or "tide_power" or "dark_heat");

    /// <summary>Null when the calculator does not know the stat. A stat that nothing changes has its basic value.</summary>
    public static double? Value(PageLine line, CalcResult result)
    {
        if (line.Stats.Length == 0) return null;
        var stat = result.Stats.GetValueOrDefault(line.Stats[0]) ?? StatRules.Get([], line.Stats[0]);
        return line.Name switch
        {
            "Effective Instant Conv" => StatRules.Combine(stat.Total, result.Value(line.Stats[1])),
            "Base Capacity" or "Bee Attack" => stat.Base + stat.Flat,
            "Capacity Multiplier" or "Attack Multiplier" => (1 + stat.Pct) * stat.Mul,
            _ => stat.Total
        };
    }

    /// <summary>In the notation of the game, such as 1253%, 33.35 or 2,673,500.</summary>
    public static string Text(PageLine line, double? value) => value is not double v ? "—" : line.Name switch
    {
        "Movespeed" or "Jump Power" => v.ToString("0.##", CultureInfo.InvariantCulture),
        "Bonus Convert Amount" or "Bee Attack" or "Red Attack" or "Blue Attack" or "Colorless Attack" => v.ToString("0", CultureInfo.InvariantCulture),
        "Base Capacity" => v.ToString("#,0", CultureInfo.InvariantCulture),
        _ => (v * 100).ToString("0", CultureInfo.InvariantCulture) + "%"
    };
}
