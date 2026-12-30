// Shared contract between the engine and the user interface. Extend with care: saved layouts depend on it.
using System.Text.Json.Serialization;

namespace HiveCalc.Core;

/// <summary>Add = flat amount, Pct = additive percent (0.10 = +10%), Mul = multiplier (1.25 = x1.25).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<EffectOp>))]
public enum EffectOp { Add, Pct, Mul }

/// <summary>One stat change from any source. See research/SCHEMA.md.</summary>
public sealed record Effect
{
    public string Stat { get; init; } = "";
    public EffectOp Op { get; init; }
    public double Value { get; init; }
    public double? Min { get; init; }
    public double? Max { get; init; }
    public double? Step { get; init; }
    public double PerLevel { get; init; }
    public string? StackOf { get; init; }
    public string? Formula { get; init; }
    public double[]? Tiers { get; init; }
    public bool PerStack { get; init; }
    public int? MaxStacks { get; init; }
    /// <summary>Human readable condition. A condition naming a buff ("Melody", "Haste") applies while that buff is on.</summary>
    public string? Cond { get; init; }
    /// <summary>player (default), bee (only its holder), color:Blue, bee:Diamond, rarity:Mythic.</summary>
    public string Scope { get; init; } = "player";
    /// <summary>Amulets roll their stats per group. Only for the pools in amulets.json, never saved with a layout.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int Group { get; init; }
}

// ---------- the saved document ----------

public sealed class HiveLayout
{
    public int FormatVersion { get; set; } = 1;
    public string Name { get; set; } = "Untitled hive";
    public string Notes { get; set; } = "";
    /// <summary>Unlocked slots, 25 to 50. Slot i sits at column i % 5, row i / 5, row 0 at the bottom. Slots at or above this are locked.</summary>
    public int SlotCount { get; set; } = 50;
    public int BeequipLimit { get; set; } = 13;
    public HiveSlot[] Slots { get; set; } = NewSlots();
    /// <summary>Gear slot (collector, bag, mask, belt, leftGuard, rightGuard, boots, parachute, sprinkler) to item id.</summary>
    public Dictionary<string, string> Gear { get; set; } = new();
    /// <summary>Amulet slot (star, ant, moon, kingBeetle, shell, stickBug, cog) to the amulet worn.</summary>
    public Dictionary<string, AmuletChoice> Amulets { get; set; } = new();
    /// <summary>Buff id to its setting. A missing buff is off.</summary>
    public Dictionary<string, BuffChoice> Buffs { get; set; } = new();
    /// <summary>Unlocked combo codes. Null means all rules are available.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public HashSet<string>? AllowedCombos { get; set; }
    public List<string> Stickers { get; set; } = new();
    /// <summary>Anything the data files do not know about, typed in by the user.</summary>
    public List<CustomEffect> Custom { get; set; } = new();
    public Scenario Scenario { get; set; } = new();
    /// <summary>What the guided start asked and the player left open. Those settings hold a neutral value. Null once all is filled in.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public HashSet<string>? Unfilled { get; set; }
    public static HiveSlot[] NewSlots() => Enumerable.Range(0, 50).Select(_ => new HiveSlot()).ToArray();
}

public sealed class HiveSlot
{
    internal HiveSlot Copy() => (HiveSlot)MemberwiseClone();
    /// <summary>Bee id, null when the slot is empty.</summary>
    public string? Bee { get; set; }
    public bool Gifted { get; set; }
    public int Level { get; set; } = 1;
    /// <summary>Mutation id from mutations.json, null for none.</summary>
    public string? Mutation { get; set; }
    public double MutationValue { get; set; }
    public BeequipChoice? Beequip { get; set; }
}

public sealed class BeequipChoice
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OwnedId { get; set; }
    public string Id { get; set; } = "";
    /// <summary>Stars in half-star steps. Older layouts may omit potential.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Potential { get; set; }
    /// <summary>Rolled value per stat, keyed by BeequipStat.Key. A missing key means the item did not roll that stat.</summary>
    public Dictionary<string, double> Values { get; set; } = new();
}

public sealed class AmuletChoice
{
    public string Id { get; set; } = "";
    /// <summary>Guaranteed stats and random rolls with their values.</summary>
    public List<Effect> Stats { get; set; } = new();
    public List<string> Passives { get; set; } = new();
}

public sealed class BuffChoice
{
    public bool On { get; set; } = true;
    /// <summary>Estimate stacks and uptime from token producers. Older and manual choices stay manual.</summary>
    public bool Auto { get; set; }
    /// <summary>Stacks, percent, or blessing amount, depending on the buff.</summary>
    public double Amount { get; set; } = 1;
    /// <summary>Average share of the time the buff is up, 0 to 1. Used for time-averaged results.</summary>
    public double Uptime { get; set; } = 1;
}

public sealed class CustomEffect
{
    public bool On { get; set; } = true;
    public string Source { get; set; } = "Custom";
    public string Stat { get; set; } = "Pollen";
    public EffectOp Op { get; set; } = EffectOp.Pct;
    public double Value { get; set; }
}

public sealed class Scenario
{
    public bool FieldBoostIncludesBase { get; set; } = true;
    public double MatchingColorGather { get; set; } = 2;
    public bool AbilityLevelIncludesBase { get; set; } = true;
    public bool MultiplyGatherMutation { get; set; }
    /// <summary>Per-layout correction of conversion speed. 1 = none.</summary>
    public double ConversionEfficiency { get; set; } = 1;
    public double BalloonHeight { get; set; } = HoneyModel.DefaultBalloonHeight;
    public double BagHeight { get; set; } = HoneyModel.DefaultBagHeight;
    /// <summary>Per-layout correction of token pickup per second. 1 = none.</summary>
    public double PickupCorrection { get; set; } = 1;
    /// <summary>Per-layout correction of all pollen. 1 = none.</summary>
    public double PollenCorrection { get; set; } = 1;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public HoneyRange? ReportRange { get; set; }
    public double PollinationFactor { get; set; } = HoneyModel.DefaultPollinationFactor;
    public double CloudShare { get; set; } = HoneyModel.DefaultCloudShare;
    public double DupedCollectShare { get; set; } = HoneyModel.DefaultDupedCollectShare;
    public double MapCorruptionShare { get; set; }
    public double LobCollectShare { get; set; }
    /// <summary>Fraction of collected Target Practice tokens with one hit. The rest miss all three.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double TargetPracticeOneHitShare { get; set; }
    /// <summary>Strength of the rescue of missed tokens by Token Links, 0 to 1. 1 = every caught Link collects every token.</summary>
    public double LinkShare { get; set; } = HoneyModel.DefaultLinkShare;
    public double GoldBalloonSizeFactor { get; set; } = 2;
    public double GoldBalloonBaseChance { get; set; } = 0.05;
    public double GoldBalloonChancePerLevel { get; set; } = 0.005;
    public double BalloonFieldBoostFactor { get; set; } = 1;
    /// <summary>Optional fractional flower shares by colour. Empty means use the field default.</summary>
    public Dictionary<string, double> FlowerShares { get; set; } = new();
    /// <summary>Field the player gathers in, e.g. "Pine Tree Forest". Named-field stats apply only there.</summary>
    public string Field { get; set; } = "Pine Tree Forest";
    public bool GoHomeWhenFull { get; set; } = true;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool BagLostOnReturn { get; set; }
    public double GatherMinutes { get; set; } = 8;
    public bool AtHive { get; set; }
    /// <summary>True: multiply each buff by its uptime. False: every buff that is on counts in full.</summary>
    public bool TimeAveraged { get; set; }
}

// ---------- results ----------

public sealed record Contribution(string Source, string SourceKind, EffectOp Op, double Value, bool Active, string? Note = null);

public sealed class StatTotal
{
    public string Stat { get; init; } = "";
    public double Base { get; set; }
    public double Flat { get; set; }
    public double Pct { get; set; }
    public double Mul { get; set; } = 1;
    /// <summary>(Base + Flat) * (1 + Pct) * Mul unless mechanics.md gives this stat its own rule.</summary>
    public double Total { get; set; }
    /// <summary>How to print Total: number, percent or multiplier.</summary>
    public string Format { get; set; } = "number";
    public string Group { get; set; } = "Other";
    public List<Contribution> Contributions { get; } = new();
}

public sealed class CalcResult
{
    public Dictionary<string, StatTotal> Stats { get; } = new(StringComparer.OrdinalIgnoreCase);
    [JsonIgnore] public double NextBloatSeconds { get; internal set; }
    public List<BeeResult> Bees { get; } = new();
    public List<ComboMatch> Combos { get; } = new();
    public List<ComboMatch> BlockedCombos { get; } = new();
    public Dictionary<string, BuffState> BuffStates { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Headline derived values (capacity in this field, convert per second, honey per pollen, honey index...).</summary>
    public List<Metric> Metrics { get; } = new();
    /// <summary>Text-only effects that cannot be tallied, such as "Token Link lobs Buzz Bomb".</summary>
    public List<(string Source, string Text)> Procs { get; } = new();
    public List<string> Warnings { get; } = new();
}

public sealed record Metric(string Id, string Name, double Value, string Format, string Group, string Explanation);
public sealed record BuffState(bool Active, double Amount, double? MaxStacks, double? DurationSec, double Uptime, string? Note)
{
    /// <summary>For automatic stacks Amount is the unconditional mean, already including downtime.</summary>
    public bool Auto { get; init; }
    public double TokenRate { get; init; }
    public double DrainRate { get; init; }
}

public sealed class BeeResult
{
    public int SlotIndex { get; init; }
    public string Bee { get; init; } = "";
    public Dictionary<string, double> Stats { get; } = new();
    public Dictionary<string, List<Contribution>> Contributions { get; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>A combo found in the hive. SlotIndexes are hive slots in the order of the combo's own slot list.</summary>
public sealed record ComboMatch(string Code, string Name, int[] SlotIndexes, int Missing)
{
    public List<SlotRequirement> Requirements { get; init; } = new();
    public string? BlockedBy { get; init; }
    public bool IsActive => Missing == 0 && BlockedBy == null;
}

public sealed record SlotRequirement(int SlotIndex, string Bee, bool Gifted, string? Mutation, string Reason);
