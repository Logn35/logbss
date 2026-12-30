using HiveCalc.Core;
using static HiveCalc.Tests.HoneyTests;

namespace HiveCalc.Tests;

public class AbilityTests
{
    // Pine Tree has all three colours. The bag only keeps conversion possible.
    private readonly HiveLayout hive = new() { Scenario = new() { Field = "Pine Tree Forest" } };
    public AbilityTests() => hive.Gear["bag"] = "coconut-canister";
    private CalcResult Calculate(GameData? data = null) => Calculator.Calculate(hive, data ?? Data);
    private static double Ability(CalcResult r) => Metric(r, "abilityRate") / LinkCalibration.For(HoneyModel.DefaultLinkShare).FillCalibration;
    private static FieldDef Pine => Data.Fields["Pine Tree Forest"];

    /// <summary>Pollen per second of a colour-blind ability that takes this much pollen per second before bonuses.</summary>
    private static double Expected(CalcResult r, BeeResult bee, double perSecond, Func<string, double>? weight = null) =>
        StatRules.Colors.Sum(c => Pine.Share(c) * (weight?.Invoke(c) ?? 1) * r.Value("Pollen") * r.Value("Pine Tree Forest Pollen") * r.Value(c + " Pollen")) *
        perSecond * bee.Stats["Class Pollen"] * r.Value("Bee Ability Pollen") * r.Value("Event Bee Ability Pollen") *
        BeeMath.ExpectedCrit(bee.Stats["Critical Chance"], bee.Stats["Critical Power"], bee.Stats["Super-Crit Chance"], bee.Stats["Super-Crit Power"]);

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1000, 11)]
    public void ScratchFollowsTabbyLoveAndGiftedAlwaysCrits(int love, double bonus)
    {
        hive.Slots[0] = new() { Bee = "Tabby", Level = 10 };
        hive.Buffs["tabby_love"] = new() { Amount = love, On = love > 0 };
        var r = Calculate();
        Assert.Equal(1, Ability(r) / Expected(r, r.Bees[0], r.Bees[0].Stats["Scratch Per Second"] * 12 * 17 * bonus), 9);
        hive.Slots[0].Gifted = true;
        r = Calculate();
        var s = r.Bees[0].Stats;
        double always = s["Critical Power"] * (1 + s["Super-Crit Chance"] * (s["Super-Crit Power"] - 1));
        double usual = BeeMath.ExpectedCrit(s["Critical Chance"], s["Critical Power"], s["Super-Crit Chance"], s["Super-Crit Power"]);
        Assert.True(always > usual);
        Assert.Equal(always / usual, Ability(r) / Expected(r, r.Bees[0], s["Scratch Per Second"] * 12 * 17 * bonus), 9);
    }

    [Fact]
    public void GiftedBeamstormTriplesWhiteAndConvertsEverything()
    {
        hive.Slots[0] = new() { Bee = "Photon", Level = 20 };
        var r = Calculate();
        double takes = r.Bees[0].Stats["Beamstorm Per Second"] * 65 * 60;
        Assert.Equal(1, Ability(r) / Expected(r, r.Bees[0], takes, _ => 2), 9);
        double plain = Metric(r, "instantShare");
        hive.Slots[0].Gifted = true;
        r = Calculate();
        takes = r.Bees[0].Stats["Beamstorm Per Second"] * 65 * 60;
        Assert.Equal(1, Ability(r) / Expected(r, r.Bees[0], takes, c => c == "White" ? 3 : 2), 9);
        Assert.True(Metric(r, "instantShare") >= Metric(r, "abilityRate") / Metric(r, "grossRate"));
        Assert.True(Metric(r, "instantShare") > plain);
    }

    [Fact]
    public void PartiesHaveOneCooldownForThePlayer()
    {
        CalcResult Buoyants(int count)
        {
            for (int i = 0; i < 50; i++) hive.Slots[i] = i < count ? new() { Bee = "Buoyant", Level = 20, Gifted = true } : new();
            return Calculate();
        }
        var fourteen = Buoyants(14);
        var eighteen = Buoyants(18);
        Assert.Equal(7.5, Metric(fourteen, "parties"), 10);
        Assert.Equal(Metric(fourteen, "parties"), Metric(eighteen, "parties"), 10);
        // The other tokens still inflate gold balloons, so more bees make more of them.
        Assert.True(Metric(eighteen, "balloonsPerSecond") > Metric(fourteen, "balloonsPerSecond"));
        Assert.True(Metric(fourteen, "goldBalloonShare") > 0.15);
        // The party alone supplies tokens that no Buoyant makes by itself.
        Assert.True(Metric(fourteen, "tokenLinks") > 0);
        Assert.True(Metric(Buoyants(1), "parties") < 7.5);
    }

    [Fact]
    public void MorphsOfDifferentBearsMultiply()
    {
        hive.Slots[0] = new() { Bee = "Bear", Level = 20 };
        hive.Buffs["black_bear_morph"] = new() { Auto = true };
        var r = Calculate();
        string[] common = ["black_bear_morph", "brown_bear_morph", "panda_bear_morph", "polar_bear_morph"];
        double p = r.BuffStates["black_bear_morph"].Uptime;
        Assert.All(common, id => Assert.Equal(p, r.BuffStates[id].Uptime, 12));
        Assert.False(r.BuffStates.ContainsKey("mother_bear_morph"));
        Assert.Equal(Math.Pow(1 + p, 4), r.Value("Pollen"), 10);
        double tokens = common.Sum(id => r.BuffStates[id].TokenRate);
        hive.Slots[0].Gifted = true;
        r = Calculate();
        double mother = r.BuffStates["mother_bear_morph"].TokenRate;
        Assert.Equal(0.1, mother / (2 * mother + common.Sum(id => r.BuffStates[id].TokenRate)), 10);
        Assert.Equal(tokens, 2 * mother + common.Sum(id => r.BuffStates[id].TokenRate), 10);
        double q = r.BuffStates["mother_bear_morph"].Uptime;
        Assert.Equal(1 + 0.5 * q, r.Value("Bee Gather Pollen"), 10);
        // Switching the morph off switches the others off too.
        hive.Buffs["black_bear_morph"].On = false;
        Assert.DoesNotContain(Calculate().BuffStates, s => s.Key.EndsWith("_bear_morph") && s.Value.Active);
    }

    [Fact]
    public void HazeCatchesBombsAndIsLimitedToOneInThreeMinutes()
    {
        hive.Slots[0] = new() { Bee = "Bomber", Level = 20 };
        for (int i = 1; i <= 12; i++) hive.Slots[i] = new() { Bee = "Fuzzy", Level = 20 };
        double before = Calculate().Bees[0].Stats["Buzz Bomb Per Second"];
        for (int i = 1; i <= 12; i++) hive.Slots[i].Gifted = true;
        var r = Calculate();
        Assert.Equal(1d / 6, Metric(r, "hazeUptime"), 10);
        double rate = r.Bees[0].Stats["Awake Share"] / Data.Tokens["Bomb"].Interval(1);
        double missed = 1 - before / rate, now = 1 - r.Bees[0].Stats["Buzz Bomb Per Second"] / rate;
        Assert.Equal(missed * 5 / 6, now, 3); // to a rounding of the walking speed
        Assert.True(r.Bees[1].Stats["Fuzz Ball Per Second"] > 0);
    }

    [Fact]
    public void ReindeerGuidanceNeedsAntlersOnPuppy()
    {
        hive.Slots[0] = new() { Bee = "Puppy", Level = 20 };
        Assert.False(Calculate().BuffStates.ContainsKey("reindeer_guidance"));
        hive.Slots[0].Beequip = BeequipBudget.Preset(Data.Beequips["Reindeer Antlers"]);
        var r = Calculate();
        var state = r.BuffStates["reindeer_guidance"];
        Assert.Equal(r.Bees[0].Stats["Fetch Per Second"] / 2, state.TokenRate, 12);
        Assert.Equal(900, state.DurationSec);
        var guidance = r.Stats["Capacity"].Contributions.Single(c => c.Source.StartsWith("Reindeer Guidance"));
        Assert.Equal(1 + 0.01 * state.Amount, guidance.Value, 12);
    }

    [Fact]
    public void OneTargetHitTradesOneOfThreeRedBoostsForFocus()
    {
        hive.Slots[0] = new() { Bee = "Precise", Level = 20 };
        hive.Buffs["red_boost"] = new() { Auto = true };
        hive.Buffs["focus"] = new() { Auto = true };
        var miss = Calculate();
        double perDrop = miss.BuffStates["red_boost"].TokenRate / 3;
        Assert.True(perDrop > 0);
        Assert.Equal(0, miss.BuffStates["focus"].TokenRate);
        foreach (double share in new[] { 0.25, 1 })
        {
            hive.Scenario.TargetPracticeOneHitShare = share;
            var hit = Calculator.Calculate(LayoutStore.Clone(hive), Data);
            Assert.Equal((3 - share) * perDrop, hit.BuffStates["red_boost"].TokenRate, 10);
            Assert.Equal(share * perDrop, hit.BuffStates["focus"].TokenRate, 10);
        }
    }

    [Fact]
    public void EveryTokenIsModelledOrListedAsNotCounted()
    {
        Assert.Empty(DataChecks.Validate(Data));
        foreach (string token in Data.Tokens.Keys)
            Assert.True(HoneyModel.ModelledAbilities.Contains(token) || Data.Uncounted.ContainsKey(token), token);
        // A new token without a model is reported, and so is one a bee has without any timing.
        var data = GameData.Load(EngineTests.Folder);
        data.Tokens["Brand New"] = new("Brand New", 10, 10, 1, 4);
        data.Bees["Basic"] = data.Bees["Basic"] with { Tokens = ["Another New"] };
        var problems = DataChecks.Validate(data);
        Assert.Contains(problems, p => p.StartsWith("Brand New"));
        Assert.Contains(problems, p => p.StartsWith("Another New"));
        Assert.Contains(HoneyModel.Uncounted(data.Bees["Basic"], false, null, data), u => u.Ability == "Another New");
        Assert.Contains(HoneyModel.Uncounted(Data.Bees["Gummy"], true, null, Data), u => u is { Ability: "Glob", Partial: false });
    }

    public static TheoryData<string> ModelledTokens => new(Data.Tokens.Keys.Where(HoneyModel.ModelledAbilities.Contains));

    /// <summary>The list of modelled abilities is not taken on trust: without the token the honey must change.</summary>
    [Theory]
    [MemberData(nameof(ModelledTokens))]
    public void ModelledTokensChangeTheHoney(string token)
    {
        var bee = Data.Bees.Values.First(b => b.Tokens.Concat(b.GiftedTokens).Any(t => HoneyModel.Token(t, b).Group == token));
        var layout = Template("Recommended - Blue");
        layout.Slots[26].Bee = bee.Id;
        layout.Scenario.FlowerShares = new() { ["Red"] = 0.3, ["White"] = 0.3, ["Blue"] = 0.4 };
        foreach (string id in new[] { "red_bomb_sync", "blue_bomb_sync" }) layout.Buffs[id] = new() { Auto = true };
        var without = GameData.Load(EngineTests.Folder);
        without.Tokens[token] = without.Tokens[token] with { Success = 0 };
        double normal = Metric(Calculator.Calculate(layout, Data), "honeyIndex"), none = Metric(Calculator.Calculate(layout, without), "honeyIndex");
        Assert.True(Math.Abs(normal / none - 1) > 1e-6, $"{token} on {bee.Id} changes nothing.");
    }

    [Fact]
    public void BeeTestKeepsTheHiveAndPicksTheBestMutation()
    {
        var layout = Template("Recommended - Blue");
        string before = System.Text.Json.JsonSerializer.Serialize(layout);
        var rows = BeeTest.Run(layout, Data, 26);
        Assert.Equal(before, System.Text.Json.JsonSerializer.Serialize(layout));
        Assert.Equal(46, rows.Count);
        Assert.True(rows.Zip(rows.Skip(1)).All(x => x.First.Value >= x.Second.Value));
        Assert.Contains("already in the hive", rows.Single(r => r.Bee == "Bear").Note);
        Assert.Contains("Not counted: Impale", rows.Single(r => r.Bee == "Vicious").Note);
        var tadpole = rows.Single(r => r.Bee == "Tadpole");
        (layout.Slots[26].Bee, layout.Slots[26].Mutation, layout.Slots[26].MutationValue) = ("Tadpole", tadpole.Mutation, tadpole.MutationValue);
        Assert.Equal(tadpole.Value, Metric(Calculator.Calculate(layout, Data), "honeyIndex"), 0);
        foreach (var mutation in Data.Mutations.Values)
        {
            (layout.Slots[26].Mutation, layout.Slots[26].MutationValue) = (mutation.Id, mutation.Range(20).Max);
            Assert.True(Metric(Calculator.Calculate(layout, Data), "honeyIndex") <= tadpole.Value * (1 + 1e-12));
        }
        Assert.Throws<ArgumentOutOfRangeException>(() => BeeTest.Run(layout, Data, 50));
    }

    [Fact]
    public void HoneydayIsOneChoiceAndOldLayoutsHaveNone()
    {
        foreach (string path in Hives())
            if (!Path.GetFileName(path).Contains("Honeyday")) Assert.Equal(Path.GetFileName(path).StartsWith("My hive") ?
                HoneydayBonus.Week : HoneydayBonus.Off, Honeyday.Get(LayoutStore.Load(path)));
        var layout = Template("Recommended - Blue");
        bool beesmas = Beesmas.IsOn(layout);
        foreach (var (bonus, factor) in new[] { (HoneydayBonus.Week, 1.25), (HoneydayBonus.Weekend, 2), (HoneydayBonus.Off, 1) })
        {
            double pollen = Calculator.Calculate(Template("Recommended - Blue"), Data).Value("Pollen");
            Honeyday.Set(layout, bonus);
            Assert.Equal(bonus, Honeyday.Get(layout));
            Assert.Equal(factor, Calculator.Calculate(layout, Data).Value("Pollen") / pollen, 10);
            Assert.Equal(beesmas, Beesmas.IsOn(layout));
        }
        layout.Custom.Add(new() { Source = "Honeyday week", Stat = "Pollen", Op = EffectOp.Mul, Value = 1.25 });
        Assert.Contains("custom effects", Assert.Single(Calculator.Calculate(layout, Data).Warnings));
        Honeyday.Set(layout, HoneydayBonus.Week);
        Assert.Contains(Calculator.Calculate(layout, Data).Warnings, w => w.Contains("counts twice"));
        Assert.Throws<ArgumentException>(() => Honeyday.Parse("sometimes"));
    }

    [Fact]
    public void LinkStrengthScalesTheRescueWithItsOwnConstants()
    {
        Assert.Equal(HoneyModel.DefaultLinkShare, new Scenario().LinkShare);
        foreach (var row in LinkCalibration.Fitted) Assert.Equal(row, LinkCalibration.For(row.Strength));
        Assert.Equal((LinkCalibration.Fitted[3].PickupPerSecond + LinkCalibration.Fitted[4].PickupPerSecond) / 2,
            LinkCalibration.For(0.75).PickupPerSecond, 12);
        Assert.Equal(LinkCalibration.For(1), LinkCalibration.For(7));

        var layout = Template("Recommended - Blue");
        double Rate(double strength)
        {
            // Same walking pickup at every strength, so only the rescue differs.
            var copy = LayoutStore.Clone(layout);
            copy.Scenario.LinkShare = strength;
            copy.Scenario.PickupCorrection = 0.1 / LinkCalibration.For(strength).PickupPerSecond;
            return Calculator.Calculate(copy, Data).BuffStates["inspire"].TokenRate;
        }
        Assert.True(Rate(0) < Rate(0.25) && Rate(0.25) < Rate(1));
    }

    [Fact]
    public void LinkStrengthsCombineWithHoneyday()
    {
        var layout = Template("Recommended - Blue");
        HoneydayBonus[] days = [HoneydayBonus.Off, HoneydayBonus.Weekend];
        var options = new OptimizerOptions { Scenarios = days, LinkShares = [0, 1], Restarts = 1, Iterations = 40, Threads = 1, Minimum = [], Maximum = [] };
        double log = 0;
        foreach (var day in days)
            foreach (double strength in new[] { 0d, 1 })
            {
                var copy = LayoutStore.Clone(layout);
                Honeyday.Set(copy, day);
                copy.Scenario.LinkShare = strength;
                log += Math.Log(Metric(Calculator.Calculate(copy, Data), "robust")) / 4;
            }
        Assert.Equal(1, HiveOptimizer.Score(layout, Data, options) / Math.Exp(log), 10);
        var win = HiveOptimizer.Optimize(layout, Data, options);
        Assert.Equal(1, HiveOptimizer.Score(win.Layout, Data, options) / win.Score, 10);
        Assert.Equal(HoneyModel.DefaultLinkShare, win.Layout.Scenario.LinkShare); // the layout keeps its own setting
        Assert.Throws<ArgumentException>(() => ScenarioScore.Variants(layout, [], [2]));

        var plain = BeeTest.Run(layout, Data, 13, cancellationToken: default).Single(r => r.Bee == "Music");
        Assert.Equal(plain.Fraction, plain.LinksOwn, 10);
        var diamond = layout.Slots[13];
        (diamond.Bee, diamond.Beequip, diamond.Mutation, diamond.MutationValue) = ("Music", null, plain.Mutation, plain.MutationValue);
        var before = Template("Recommended - Blue");
        before.Scenario.LinkShare = layout.Scenario.LinkShare = 1;
        Assert.Equal(plain.LinksFull, Metric(Calculator.Calculate(layout, Data), "honeyIndex") /
            Metric(Calculator.Calculate(before, Data), "honeyIndex") - 1, 10);
    }

    [Fact]
    public void ScenarioScoreIsTheGeometricMeanAndTheOptimizerUsesIt()
    {
        var layout = Template("Recommended - Blue");
        var rows = Honeyday.Compare(layout, Data);
        Assert.Equal([HoneydayBonus.Off, HoneydayBonus.Week, HoneydayBonus.Weekend], rows.Select(r => r.Bonus));
        Assert.All(rows, row => Assert.True(row.Honey > 0));
        Assert.All(rows, row => Assert.True(row.Fill > 0));
        var options = new OptimizerOptions
        {
            Scenarios = [HoneydayBonus.Off, HoneydayBonus.Week, HoneydayBonus.Weekend], Restarts = 1, Iterations = 60, Threads = 1, Minimum = [], Maximum = []
        };
        double mean = Math.Cbrt(rows[0].Robust * rows[1].Robust * rows[2].Robust);
        Assert.Equal(1, HiveOptimizer.Score(layout, Data, options) / mean, 10);
        var win = HiveOptimizer.Optimize(layout, Data, options);
        Assert.Equal(1, win.StartScore / mean, 10);
        Assert.Equal(1, HiveOptimizer.Score(win.Layout, Data, options) / win.Score, 10);
        Assert.Equal(HoneydayBonus.Off, Honeyday.Get(win.Layout)); // the layout keeps its own setting
        Assert.True(win.Score >= mean);
    }

    [Fact]
    public void HoneydayComparisonRetainsBoostAndCustomBonusWarnings()
    {
        var layout = Template("Recommended - Blue");
        Assert.Empty(Honeyday.ComparisonWarnings(Honeyday.Compare(layout, Data)));
        layout.Buffs["field_boost"] = new() { Amount = 4 };
        layout.Custom.Add(new() { Source = "Honeyday week", Stat = "Pollen", Op = EffectOp.Mul, Value = 1.25 });
        var rows = Honeyday.Compare(layout, Data);
        Assert.All(rows, row => Assert.True(row.UnknownBalloonGrowth));
        Assert.Equal([false, true, true], rows.Select(row => row.DuplicateBonus));
        Assert.Equal(2, Honeyday.ComparisonWarnings(rows).Count());
        layout.Scenario.BalloonFieldBoostFactor = 1.4;
        Assert.All(Honeyday.Compare(layout, Data), row => Assert.False(row.UnknownBalloonGrowth));
    }

    [PrivateFact(PrivateFiles.Gear)]
    public void WeekendMutationSearchOnlyKeepsAnEligibleBeequip()
    {
        var layout = Template("Recommended - your gear");
        Honeyday.Set(layout, HoneydayBonus.Weekend);
        const int slot = 12; // Replace the existing Pinecone to keep the case at 11.
        var bee = layout.Slots[slot];
        bee.Bee = "Tadpole";
        var item = BeequipBudget.GoodRoll(Data.Beequips["Bubble Light"]);
        bee.Beequip = item;
        var best = BeeTest.BestMutation([layout], Data, slot, "honeyIndex");
        Assert.Equal(best.Mutation == "Energy", bee.Beequip != null);
        Assert.Empty(best.Result.Warnings);
        double Score(string? id)
        {
            bee.Mutation = id;
            bee.MutationValue = id == null ? 0 : Data.Mutations[id].Range(bee.Level).Max;
            bee.Beequip = id == "Energy" ? item : null;
            return Metric(Calculator.Calculate(layout, Data), "honeyIndex");
        }
        Assert.Equal(best.Score, Data.Mutations.Keys.Cast<string?>().Append(null).Max(Score), 2);
    }

    [Fact]
    public void WeekendSwapsAreRealImprovements()
    {
        var layout = Template("Recommended - Blue");
        var swaps = Honeyday.BestSwaps(layout, Data, HoneydayBonus.Weekend);
        Assert.InRange(swaps.Count, 1, 3);
        Honeyday.Set(layout, HoneydayBonus.Weekend);
        double before = Metric(Calculator.Calculate(layout, Data), "honeyIndex");
        var slot = layout.Slots[swaps[0].Slot];
        Assert.Equal(swaps[0].From, slot.Bee);
        (slot.Bee, slot.Mutation, slot.MutationValue) = (swaps[0].To, swaps[0].Mutation, swaps[0].MutationValue);
        if (slot.Beequip != null && Data.Beequips[slot.Beequip.Id].Requires.Unmet(Data.Bees[slot.Bee], slot, Data).Any()) slot.Beequip = null;
        Assert.Equal(swaps[0].Fraction, Metric(Calculator.Calculate(layout, Data), "honeyIndex") / before - 1, 10);
    }
}
