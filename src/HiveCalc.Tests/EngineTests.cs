using HiveCalc.Core;
using static HiveCalc.Core.EffectOp;

namespace HiveCalc.Tests;

public class EngineTests
{
    internal static readonly string Folder = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../..", "data"));
    internal static readonly GameData Data = GameData.Load(Folder);
    private readonly HiveLayout hive = new();
    private CalcResult Calculate() => Calculator.Calculate(hive, Data);
    private void Add(string name, double value, EffectOp op = Pct) =>
        hive.Custom.Add(new CustomEffect { Stat = name, Op = op, Value = value });
    private static double Metric(CalcResult r, string id) => r.Metrics.Single(m => m.Id == id).Value;

    // Shared hidden colour rolls inferred from the 28 Dec HUD, fixture only.
    [Theory]
    [InlineData("Off", false, false, 1, 260992083)]
    [InlineData("Pepper Patch", false, false, 1, 322435392)]
    [InlineData("Blue Flower Field", false, false, 1, 457535952)]
    [InlineData("Pine Tree Forest", false, false, 1, 630132389)]
    [InlineData("Off", true, false, 1, 262468402)]
    [InlineData("Spider Field", true, false, 1, 295547891)]
    [InlineData("Sunflower Field", true, false, 1, 340099162)]
    [InlineData("Off", true, true, 1, 291467522)]
    [InlineData("Rose Field", true, true, 1, 360085424)]
    [InlineData("Pine Tree Forest", true, false, 1, 633696774)]
    [InlineData("Pine Tree Forest", true, true, 1, 703711484)]
    [InlineData("Pine Tree Forest", true, true, 1.0714166095867022, 749864204)]
    public void DisplayedCapacity(string field, bool puff, bool melody, double bloat, int expected)
    {
        hive.Scenario.Field = field;
        if (field == "Off") hive.Scenario.FlowerShares["White"] = 0;
        Add("Capacity", 2673500, AddOp);
        foreach (double m in new[] { 3, 2.5, 1.25, 1.3, 2, 1.78 }) Add("Capacity", m, Mul);
        Add("Capacity", 1.25 + (melody ? .25 : 0));
        if (puff) hive.Buffs["puffshroom_blessing"] = new() { Amount = 4 };
        Add("Red Field Capacity", .25);
        Add("Blue Field Capacity", .9845664386);
        Add("Blue Field Capacity", bloat, Mul);
        Add("White Field Capacity", .126032273);
        Add("Pine Tree Forest Capacity", .29);
        Assert.Equal(expected, Math.Round(Metric(Calculate(), "capacity")));
    }

    [Fact]
    public void TablesAreComplete()
    {
        Assert.Empty(DataChecks.Validate(Data));
        Assert.Equal(204, Data.Combos.Count);
        Assert.Equal(46, Data.Bees.Count);
        Assert.Equal(276, Data.Buffs.Count); // The full-drive bonus is derived.
        Assert.Equal(17, Data.Fields.Count);
        Assert.Equal(0.8499298738, Data.Fields["Pine Tree Forest"].Blue, 10);
        Assert.Equal((20d, 60d), Data.Mutations["ConvRateAdd"].Range(13));
    }

    [Fact]
    public void SameTypeGiftedCountsOnceAndGiftedMultipliersAddTheirParts()
    {
        hive.Slots[0] = new() { Bee = "Buoyant", Gifted = true };
        hive.Slots[1] = new() { Bee = "Bumble", Gifted = true };
        hive.Slots[2] = new() { Bee = "Buoyant", Gifted = true };
        Add("Capacity", 200, AddOp);
        Add("Capacity", 0.5);
        Add("Capacity", 0.25);
        Add("Capacity", 2, Mul);
        var t = Calculate().Stats["Capacity"];
        Assert.Equal(2, t.Contributions.Count(c => c.SourceKind == "Gifted"));
        Assert.All(t.Contributions.Where(c => c.SourceKind == "Gifted"), c => Assert.Contains("x1.3", c.Note));
        Assert.Equal(2.6, t.Mul, 9);
        Assert.Equal(910, t.Total, 8);
    }

    private const EffectOp AddOp = EffectOp.Add;

    [Fact]
    public void NamedFieldAndColorCapacityAndPollenAreDistinct()
    {
        hive.Scenario.FlowerShares = new() { ["White"] = 0.25, ["Blue"] = 0.75 };
        Add("Capacity", 100, AddOp);
        Add("Blue Field Capacity", 1);
        Add("White Field Capacity", 0.4);
        Add("Pine Tree Forest Capacity", 0.2);
        Add("Pine Tree Forest Capacity", 0.3);
        Add("Pollen", 1);
        Add("Blue Pollen", 2);
        Add("Pine Tree Forest Pollen", 3);
        Add("Bee Ability Pollen", 4);
        Add("Bubble Pollen", 5);
        var r = Calculate();
        Assert.Equal(288.75, Metric(r, "capacity"), 8);
        Assert.Equal(720, Metric(r, "blueBubble"), 8);
    }

    [Fact]
    public void CanisterAppliesNamedBonusOnlyInCoconutField()
    {
        hive.Gear["bag"] = "coconut-canister";
        Assert.Equal(1000000, Metric(Calculate(), "capacity"), 6);
        hive.Scenario.Field = "Coconut Field";
        Assert.Equal(1250000, Metric(Calculate(), "capacity"), 6);
    }

    [Fact]
    public void OrdinaryInstantSumsAndUniqueStepsMultiplyRemaining()
    {
        Add("Instant Conversion", 0.25);
        Add("Instant Conversion", 0.25);
        Add("Instant White Conversion", 0.2);
        Add("Unique Instant Conversion", 0.5);
        Add("Unique Instant Conversion", 0.5);
        var r = Calculate();
        Assert.Equal(0.5, r.Stats["Instant Conversion"].Total);
        Assert.Equal(0.75, r.Stats["Unique Instant Conversion"].Total);
        Assert.Equal(0.9, Metric(r, "whiteInstant"), 9);
        Assert.Equal(0.875, Metric(r, "blueInstant"), 9);
    }

    [Fact]
    public void GiftedDemonAddsToItsBaseThenMutationConvertsRemainder()
    {
        hive.Slots[0] = new() { Bee = "Demon", Gifted = true, Mutation = "InstantConversion", MutationValue = 0.10 };
        Add("Instant Bee Gather Conversion", 0.5);
        var stats = Calculate().Bees[0].Stats;
        Assert.Equal(0.28, stats["Instant Conversion"], 9);
        Assert.Equal(0.64, stats["Gather Instant Conversion"], 9);
        Assert.Equal(0.85, stats["Gathering Flames Chance"], 9);
    }

    [Fact]
    public void CritAndAttackUseDifferentSuperFactors()
    {
        hive.Slots[0].Bee = "Basic";
        Add("Critical Chance", 0.8);
        Add("Super-Crit Chance", 0.3);
        var r = Calculate();
        Assert.Equal(2.28, Metric(r, "expectedCrit"), 9);
        Assert.Equal(1.9584, Metric(r, "critAttack"), 9);
        Add("Critical Power", 1);
        Add("Critical Power", 1.5, Mul);
        Assert.Equal(4.5, Calculate().Stats["Critical Power"].Total);
    }

    [Fact]
    public void GiftedLevelTwentyBasicBee()
    {
        hive.Slots[0] = new() { Bee = "Basic", Gifted = true, Level = 20 };
        Add("Convert Rate", 1);
        Add("Convert Rate At Hive", 1);
        var r = Calculate();
        var s = Assert.Single(r.Bees).Stats;
        Assert.Equal(29, s["Gather"]);
        Assert.Equal(696, s["Convert Field"]);
        Assert.Equal(1392, s["Convert At Hive"]);
        Assert.Equal(206.366491031949, Metric(r, "hiveConvert"), 8);
        Assert.Equal(1.5, s["Attack"]);
        Assert.Equal(39, s["Energy"]);
        Assert.Equal(21.98, s["Speed"], 9);
        Assert.Equal(3, s["Ability Level Multiplier"]);
    }

    [Fact]
    public void GatherMutationAndMatchingColorOptions()
    {
        hive.Slots[0] = new() { Bee = "Basic", Level = 11, Mutation = "GatherMul", MutationValue = 1.2 };
        hive.Slots[1].Bee = "Bumble";
        var r = Calculate();
        Assert.Equal(17, r.Bees[0].Stats["Gather"]);
        Assert.Equal(2 * Data.Bees["Bumble"].Gather, r.Bees[1].Stats["Blue Gather"]);
        hive.Scenario.MultiplyGatherMutation = true;
        hive.Scenario.MatchingColorGather = 1.5;
        hive.Scenario.AbilityLevelIncludesBase = false;
        r = Calculate();
        Assert.Equal(18, r.Bees[0].Stats["Gather"]);
        Assert.Equal(1.1, r.Bees[0].Stats["Ability Level Multiplier"], 9);
        Assert.Equal(Math.Floor(1.5 * Data.Bees["Bumble"].Gather + 0.5), r.Bees[1].Stats["Blue Gather"]);
    }

    [Fact]
    public void ColorConvertRateAndPassOnlyAffectEligibleBees()
    {
        hive.Slots[0].Bee = "Basic";
        hive.Slots[1].Bee = "Bumble";
        hive.Buffs["x2_convert_speed"] = new();
        Add("Blue Bee Convert Rate", 0.25);
        Add("Blue Bee Convert Rate", 2, Mul);
        Add("Convert Rate At Hive", 0.5);
        var r = Calculate();
        Assert.Equal(80, r.Bees[0].Stats["Convert Field"]);
        Assert.Equal(200, r.Bees[1].Stats["Convert Field"]);
        Assert.Equal(300, r.Bees[1].Stats["Convert At Hive"]);
        hive.Buffs.Remove("x2_convert_speed");
        var off = Calculate();
        Assert.Equal(off.Value("Convert Rate"), r.Value("Convert Rate"));
        foreach (string id in new[] { "hiveConvert", "balloonConvert" })
            Assert.Equal(2 * Metric(off, id), Metric(r, id), 8);
    }

    [Fact]
    public void ShimmerWeightsHiveConversionAndGiftedReplacesPlain()
    {
        hive.Slots[0] = new() { Bee = "Diamond", Level = 20, Gifted = true };
        hive.Slots[1].Bee = "Basic";
        var r = Calculate();
        Assert.Equal(2.5, r.Bees[0].Stats["Shimmer"]);
        double diamond = 5220 / (4 + 2 * 30.170639734682457 / 21.98);
        double basic = 96 / (4 + 2 * 29.44769649734933 / 14);
        Assert.Equal((diamond * 2.5 + basic) / (diamond + basic), Metric(r, "shimmer"), 8);
    }

    [Theory]
    [InlineData(0, 30.170639734682, 34.908886805511)]
    [InlineData(1, 29.447696497349, 33.432594051315)]
    [InlineData(2, 29.226911109455, 34.096557142914)]
    [InlineData(27, 33.501730298598, 29.203)]
    [InlineData(46, 43.673920238513, 33.432594051315)]
    public void FlightMatchesPineCheeseRows(int i, double bagDistance, double balloonDistance)
    {
        hive.Slots[i] = new() { Bee = "Buoyant", Level = 11, Mutation = "Movespeed", MutationValue = 3 };
        Add("Bee Movespeed", 0.2);
        var r = Calculate();
        const double speed = (14 + 3) * 1.3 * 1.2;
        Assert.Equal(300 / (3 + 2 * bagDistance / speed), Metric(r, "hiveConvert"), 8);
        Assert.Equal(900 / (3 + 2 * balloonDistance / speed), Metric(r, "balloonConvert"), 8);
        hive.Scenario.BalloonHeight = 5;
        Assert.Equal(3 * Metric(r, "hiveConvert"), Metric(Calculate(), "balloonConvert"), 8);
    }

    [Fact]
    public void ConditionalComboUsesRaisedCapAndAveragedUptime()
    {
        hive.Slots[0].Bee = "Hasty";
        hive.Slots[5].Bee = "Ninja";
        hive.Slots[10].Bee = "Lion";
        var off = Assert.Single(Calculate().Stats["Bee Attack Speed"].Contributions);
        Assert.False(off.Active);
        Assert.Contains("Haste", off.Note);
        Add("Max Haste Stacks", 2, AddOp);
        Add("Haste Duration", 0.5, Mul);
        hive.Scenario.TimeAveraged = true;
        hive.Buffs["haste"] = new() { Amount = 15, Uptime = 0.5 };
        var r = Calculate();
        Assert.Equal(12, r.BuffStates["haste"].Amount);
        Assert.Equal(10, r.BuffStates["haste"].DurationSec);
        Assert.Equal(32, r.Stats["Player Movespeed"].Total, 8);
        Assert.Equal(1.12, r.Stats["Bee Attack Speed"].Total, 8);
    }

    [Fact]
    public void StackSliderAndBadgeInputs()
    {
        hive.Buffs["field_boost"] = new() { Amount = 4 };
        hive.Buffs["blue_boost"] = new() { Amount = 12 };
        hive.Buffs["bubble_bloat"] = new() { Amount = 1.25 };
        hive.Buffs["badge_honey"] = new() { Amount = 3 };
        var r = Calculate();
        Assert.Equal(5, r.Stats["Pine Tree Forest Pollen"].Total);
        Assert.Equal(3, r.Stats["Blue Pollen"].Total, 9);
        Assert.Equal(3.5, r.Stats["Blue Field Capacity"].Total);
        Assert.Equal(1.9, r.Stats["Convert Rate"].Total);
        hive.Scenario.FieldBoostIncludesBase = false;
        Assert.Equal(4, Calculate().Stats["Pine Tree Forest Pollen"].Total);
        Assert.Equal(0.0018, BuffFormula.Evaluate("floor(x/10)*0.0003", 65), 9);
        Assert.Equal(1.05, BuffFormula.Evaluate("1.01+0.04*pow(x/24, 0.7)", 24));
        Assert.Throws<FormatException>(() => BuffFormula.Evaluate("eval(1)", 1));
    }

    [Fact]
    public void StickersCountOnceAndMaximumSupersedesBase()
    {
        hive.Stickers.AddRange(["Flying Rad Bee", "Flying Rad Bee"]);
        var r = Calculate();
        Assert.Equal(1.05, r.Stats["Pollen"].Total);
        Assert.Equal(1.02, r.Stats["Red Pollen"].Total);
        hive.Buffs["sticker_stack_max"] = new();
        r = Calculate();
        Assert.False(r.BuffStates["sticker_stack_base"].Active);
        Assert.DoesNotContain(r.Stats["Red Pollen"].Contributions, c => c.SourceKind == "Sticker" && c.Active);
    }

    [Fact]
    public void StarPassiveIsCountedOnceAndUnownedAuraWarns()
    {
        hive.Amulets["star"] = new() { Id = "star_supreme", Passives = ["Pop Star"] };
        hive.Buffs["pop_star_passive"] = new();
        hive.Buffs["pop_star_aura"] = new() { Amount = 120 };
        var r = Calculate();
        Assert.Equal(1.25, r.Stats["Blue Field Capacity"].Total);
        Assert.Equal(3.2, r.Stats["Blue Pollen"].Total, 8);
        hive.Amulets.Clear();
        Assert.Contains(Calculate().Warnings, w => w.Contains("Pop Star Aura"));
    }

    [Fact]
    public void AllBuffRowsCanBeEvaluatedTogether()
    {
        foreach (var id in Data.Buffs.Keys) hive.Buffs[id] = new() { Amount = 1000 };
        foreach (var (i, id) in Data.Bees.Keys.Index()) hive.Slots[i] = new() { Bee = id, Level = 25, Gifted = true };
        var r = Calculate();
        Assert.All(r.Metrics, m => Assert.True(double.IsFinite(m.Value), m.Id));
        Assert.Equal(Data.Buffs.Count, r.BuffStates.Count);
        Assert.False(r.BuffStates["oil"].Active);
    }

    [Fact]
    public void ActiveSprintersChangesHasteCapBeforeAndAfterToggle()
    {
        var combo = Data.Combos["HC447"];
        var placement = ComboFinder.Placements(combo).First();
        foreach (var (j, i) in placement.Index()) hive.Slots[i] = new()
        {
            Bee = combo.Slots[j].Bee, Gifted = true, Mutation = "AbilityRate", MutationValue = 1.01
        };
        var off = Calculate().BuffStates["haste"];
        Assert.False(off.Active);
        Assert.Equal(12, off.MaxStacks);
        Assert.Equal(10, off.DurationSec);
        hive.Buffs["haste"] = new() { Amount = 12 };
        // 20 base × 1.15 gifted Hasty × 2.2 for twelve stacks.
        Assert.Equal(50.6, Calculate().Stats["Player Movespeed"].Total, 8);
    }

    [Fact]
    public void ScopeAndFieldConditionsSelectOnlyMatchingTargets()
    {
        var d = new GameData();
        foreach (string id in new[] { "Basic", "Bumble" }) d.Bees[id] = Data.Bees[id];
        d.Gear["item"] = new() { Id = "item", Name = "Hat", Effects =
        [
            new() { Stat = "Bee Attack", Value = 2, Scope = "color:Blue" },
            new() { Stat = "Bee Attack", Value = 1, Scope = "rarity:Common" },
            new() { Stat = "Pollen", Value = 0.5, Op = Pct, Cond = "in blue fields" },
            new() { Stat = "Pollen", Value = 0.7, Op = Pct, Cond = "in red fields" }
        ] };
        hive.Slots[0].Bee = "Basic";
        hive.Slots[1].Bee = "Bumble";
        hive.Gear["mask"] = "item";
        var r = Calculator.Calculate(hive, d);
        Assert.Equal(2, r.Bees[0].Stats["Attack"]);
        Assert.Equal(d.Bees["Bumble"].Attack + 2, r.Bees[1].Stats["Attack"]);
        Assert.Equal(1.5, r.Stats["Pollen"].Total);
        Assert.Contains(r.Stats["Pollen"].Contributions, c => !c.Active && c.Note != null);
    }

    [Fact]
    public void TabbyAndDriveCountersAreNotDoubleCounted()
    {
        hive.Slots[0].Bee = "Tabby";
        hive.Slots[1].Bee = "Digital";
        hive.Buffs["tabby_love"] = new() { Amount = 1000 };
        hive.Buffs["red_drive_bee"] = new() { Amount = 100 };
        var r = Calculate();
        Assert.Equal(Data.Bees["Tabby"].Gather * 11, r.Bees[0].Stats["Gather"]);
        Assert.Equal(Data.Bees["Tabby"].Convert * 11, r.Bees[0].Stats["Convert"]);
        Assert.Equal(Data.Bees["Digital"].Attack + 3, r.Bees[1].Stats["Attack"], 9);
    }
}
