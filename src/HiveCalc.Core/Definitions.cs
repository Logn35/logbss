using System.Text.Json;
using System.Text.Json.Serialization;

namespace HiveCalc.Core;

public sealed record TokenDef(string Name, double Use, double Try, double Success, double Lifespan)
{
    public double Interval(double abilityRate) => abilityRate <= 0 || Success <= 0 ? double.PositiveInfinity :
        (Use + Try * (1 / Math.Min(1, Success * abilityRate) - 1)) / abilityRate;
}

public sealed record FieldDef(string Name, double Red, double White, double Blue, int FlowerCount = 0, string? Colour = null)
{
    public double Share(string color) => color switch { "Red" => Red, "White" => White, "Blue" => Blue, _ => 0 };
    public static FieldDef Resolve(Scenario scenario, GameData data)
    {
        var s = scenario.FlowerShares;
        if (s is { Count: > 0 }) return new(scenario.Field, s.GetValueOrDefault("Red"), s.GetValueOrDefault("White"), s.GetValueOrDefault("Blue"),
            data.Fields.GetValueOrDefault(scenario.Field)?.FlowerCount ?? 0);
        if (data.Fields.TryGetValue(scenario.Field, out var field)) return field;
        var c = StatRules.FieldColor(scenario.Field, data);
        return new(scenario.Field, c == "Red" ? 1 : 0, c == "White" ? 1 : 0, c == "Blue" ? 1 : 0);
    }
}

public sealed record BeeDef
{
    public required string Id { get; init; }
    public string Name { get; init; } = "";
    public string Color { get; init; } = "Colorless";
    public string Rarity { get; init; } = "";
    public double Gather { get; init; }
    public double GatherTime { get; init; }
    public double Convert { get; init; }
    public double ConvertTime { get; init; }
    public double Attack { get; init; }
    public double AttackMul { get; init; } = 1;
    public double? Energy { get; init; }
    public double Speed { get; init; }
    public double CritChance { get; init; }
    public double SuperCritChance { get; init; }
    public double InstantConversion { get; init; }
    public Effect[] GiftedEffects { get; init; } = [];
    public string[] Tokens { get; init; } = [];
    public string[] GiftedTokens { get; init; } = [];
    public PassiveDef[] Passives { get; init; } = [];
    public string? FavTreat { get; init; }
    public bool EventUnique { get; init; }
}

public sealed record PassiveDef(string Name, string Text, Effect[] Effects, bool GiftedOnly, bool ReplacedWhenGifted = false, string? Needs = null);
public sealed record StickerDef(string Name, string Type, Effect[] Effects)
{
    public string Id => Name;
}

public sealed record MutationRange(double Min, double Max);
public sealed record MutationDef
{
    public required string Id { get; init; }
    public string Name { get; init; } = "";
    public string Group { get; init; } = "";
    public string Stat { get; init; } = "";
    public EffectOp Op { get; init; }
    public double Step { get; init; }
    public double[] Min { get; init; } = [];
    public double[] Max { get; init; } = [];
    public MutationRange? Level1 { get; init; }
    public MutationRange? Level25 { get; init; }

    public (double Min, double Max) Range(int level)
    {
        double At(double[] pair)
        {
            if (pair.Length == 0) return 0;
            var value = pair[0] + (pair[^1] - pair[0]) * (Math.Clamp(level, 1, 25) - 1) / 24;
            return Step > 0 ? Math.Round(value / Step, MidpointRounding.AwayFromZero) * Step : value;
        }
        return Level1 != null && Level25 != null
            ? (At([Level1.Min, Level25.Min]), At([Level1.Max, Level25.Max])) : (At(Min), At(Max));
    }
}

public sealed record BeequipDef
{
    public required string Id { get; init; }
    public string Name { get; init; } = "";
    public string Rarity { get; init; } = "";
    public int? Limit { get; init; }
    public bool Released { get; init; } = true;
    public BeequipRequirements Requires { get; init; } = new();
    public Dictionary<string, double>? GoodRoll { get; init; }
    public BeequipStat[] Stats { get; init; } = [];
}

public sealed record BeequipRequirements
{
    public int Level { get; init; }
    public string[]? Types { get; init; }
    public string[]? Rarities { get; init; }
    public string? Color { get; init; }
    public bool Gifted { get; init; }
    public string? Mutation { get; init; }
    public string[] AbilityTags { get; init; } = [];

    public IEnumerable<string> Unmet(BeeDef bee, HiveSlot slot, GameData? data = null)
    {
        if (slot.Level < Level) yield return $"level {Level} or higher";
        if (Gifted && !slot.Gifted) yield return "gifted";
        if (Mutation != null)
        {
            var group = slot.Mutation == null ? null : data?.Mutations.GetValueOrDefault(slot.Mutation)?.Group ?? slot.Mutation;
            if (Mutation == "Any" && group == null) yield return "a mutation";
            if (Mutation != "Any" && group != Mutation) yield return $"{Mutation} mutation";
        }
        foreach (var tag in AbilityTags)
            if (!bee.Tokens.Concat(slot.Gifted ? bee.GiftedTokens : []).Any(t => t.Contains(tag, StringComparison.OrdinalIgnoreCase)))
                yield return $"{tag} ability";
        if (Types is { Length: > 0 } && !Types.Contains(bee.Id, StringComparer.OrdinalIgnoreCase))
            yield return $"bee type {string.Join(" or ", Types)}";
        if (Rarities is { Length: > 0 } && !Rarities.Contains(bee.Rarity, StringComparer.OrdinalIgnoreCase))
            yield return string.Join(" or ", Rarities);
        if (!string.IsNullOrEmpty(Color) && !Color.Equals(bee.Color, StringComparison.OrdinalIgnoreCase))
            yield return $"{Color} bee";
    }
}

public sealed record BeequipStat
{
    public string Stat { get; init; } = "";
    public EffectOp Op { get; init; }
    public string Target { get; init; } = "bee";
    public double? BaseMin { get; init; }
    public double? BaseMax { get; init; }
    public double? MaxTotal { get; init; }
    public double? BaseChance { get; init; }
    public double? BaseChanceMax { get; init; }
    public double? UpgradeWeightMax { get; init; }
    public double? UpgradeStepMax { get; init; }
    public string? Bugged { get; init; }
    public double? UpgradeWeight { get; init; }
    public int? MaxUpgrades { get; init; }
    public double? UpgradeStep { get; init; }
    public bool CausticOnly { get; init; }
    public bool Token { get; init; }
    /// <summary>A token that fewer than half of these items have, such as Melody on a Whistle. Never assumed, only typed in.</summary>
    [JsonIgnore] public bool RareToken => Token && (BaseChance ?? 1) < .5;
    [JsonIgnore] public string Key => $"{Target}:{Stat}:{Op}";
}

public sealed record ComboSlot(int Col, int Row, string Bee, bool Gifted = false);
public sealed record ProcDef(JsonElement Proc, string Text);
public sealed record ComboDef
{
    public required string Code { get; init; }
    public string Name { get; init; } = "";
    public string? Mutation { get; init; }
    public ComboSlot[] Slots { get; init; } = [];
    public string[] Text { get; init; } = [];
    public Effect[] Effects { get; init; } = [];
    public ProcDef[] Procs { get; init; } = [];
}

public sealed record GearDef
{
    public required string Id { get; init; }
    public string Name { get; init; } = "";
    public string Slot { get; init; } = "";
    public Effect[] Effects { get; init; } = [];
    public JsonElement Passive { get; init; }
    public JsonElement Tool { get; init; }
    public JsonElement Sprinkler { get; init; }
    /// <summary>Effects of the item without a model, in player words.</summary>
    public string? Uncounted { get; init; }
    /// <summary>Values of the item that are assumed, not published.</summary>
    public string? Assumed { get; init; }
    public bool Unobtainable { get; init; }
}

public sealed record CountRange(int Min = 0, int Max = 0);
public sealed record AmuletGroup(int Group, int Select);
public sealed record AmuletDef
{
    public required string Id { get; init; }
    public string Name { get; init; } = "";
    public string Slot { get; init; } = "";
    public string Tier { get; init; } = "";
    public Effect[] Guaranteed { get; init; } = [];
    public CountRange RollCount { get; init; } = new();
    public Effect[] Pool { get; init; } = [];
    public AmuletGroup[] Groups { get; init; } = [];
    public CountRange PassiveCount { get; init; } = new();
    public string[] Passives { get; init; } = [];
}

public sealed record StarPassive(string Name, Effect[] Permanent, Effect[] Active, string Trigger);

public sealed record BuffDef
{
    public required string Id { get; init; }
    public string Name { get; init; } = "";
    public string Category { get; init; } = "";
    public Effect[] Effects { get; init; } = [];
    public double? MaxStacks { get; init; }
    public double? DurationSec { get; init; }
    public JsonElement Inputs { get; init; }
    public JsonElement Scaling { get; init; }
    public string[] ExclusiveWith { get; init; } = [];
    public string[] ComboModifiers { get; init; } = [];
    /// <summary>Works only while one of these items is worn. Empty if it does not depend on gear.</summary>
    public string[] RequiresGear { get; init; } = [];
    /// <summary>Works only with this Star Amulet passive.</summary>
    /// <summary>The amount a macro keeps up after a few hours with the required item. Used when that item is suggested.</summary>
    public double? SustainedAmount { get; init; }
    public string? RequiresPassive { get; init; }
    public bool PerField { get; init; }
    public string? Description { get; init; }
}
